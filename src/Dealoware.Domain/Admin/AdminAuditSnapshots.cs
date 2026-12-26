using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dealoware.Domain.FieldAcl;

namespace Dealoware.Domain.Admin;

/// <summary>
/// FieldPolicy-only audit snapshots. Secrets are never serialized.
/// Bodies over 4 KiB are truncated with original length and SHA-256.
/// Forbidden-key stripping also runs on the write path (Truncate / recorder).
/// </summary>
public static class AdminAuditSnapshots
{
    public const int MaxSnapshotChars = 4096;
    public const int TruncateKeepChars = 4000;
    public const int MaxInputUtf8Bytes = 64 * 1024;
    public const int MaxDepth = 8;

    /// <summary>
    /// Stored when the input is not valid JSON, exceeds size/depth limits,
    /// or truncation would break JSON. Raw caller input is never persisted.
    /// </summary>
    public const string FailClosedPlaceholder = """{"_invalid":true}""";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        MaxDepth = MaxDepth
    };

    /// <summary>
    /// Normalized fragments. A key is stripped when its normalized form
    /// contains any of these, or equals <c>code</c> / <c>key</c> exactly.
    /// </summary>
    private static readonly string[] ForbiddenFragments =
    [
        "password",
        "passwd",
        "pwd",
        "secret",
        "token",
        "jwt",
        "bearer",
        "authorization",
        "cookie",
        "session",
        "apikey",
        "hmac",
        "totp",
        "otp",
        "recovery",
        "salt",
        "hash",
        "turnstile",
        "credential",
        "privatekey",
        "signature",
        "passphrase",
        "accesskey",
        "verifier"
    ];

    /// <summary>
    /// Serializes FieldPolicy-readable fields only. Forbidden secret keys are dropped.
    /// </summary>
    public static string FromAllowedFields(
        IFieldPolicy policy,
        FieldPrincipal principal,
        IReadOnlyDictionary<FieldClass, object?> values,
        FieldResourceContext? resourceContext = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(values);

        var context = resourceContext ?? new FieldResourceContext();
        var allowed = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (field, value) in values)
        {
            if (IsForbiddenKey(field.Name))
                continue;
            if (!policy.Evaluate(principal, field, FieldAction.Read, context))
                continue;
            allowed[field.Name] = value;
        }

        return Truncate(JsonSerializer.Serialize(allowed, JsonOptions));
    }

    /// <summary>
    /// Serializes a caller-supplied dictionary after stripping secret keys.
    /// Use when FieldPolicy has already selected the fields.
    /// </summary>
    public static string FromAllowedDictionary(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var allowed = values
            .Where(kv => !IsForbiddenKey(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        return Truncate(JsonSerializer.Serialize(allowed, JsonOptions));
    }

    /// <summary>
    /// Write-path sanitize: size/depth caps, strip forbidden keys, then truncate.
    /// Invalid JSON and truncation that breaks JSON store a fixed placeholder.
    /// </summary>
    public static string Truncate(string? snapshot)
    {
        if (snapshot is null)
            return string.Empty;

        var stripped = StripForbiddenKeys(snapshot) ?? FailClosedPlaceholder;
        if (stripped.Length <= MaxSnapshotChars)
            return stripped;

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stripped)));
        var keep = Math.Min(TruncateKeepChars, stripped.Length);
        var candidate = stripped[..keep]
                        + $"... [TRUNCATED, originalLength={stripped.Length}, sha256={hash}]";
        if (IsValidJson(candidate))
            return candidate;

        return $"{{\"_invalid\":true,\"originalLength\":{stripped.Length},\"sha256\":\"{hash}\"}}";
    }

    /// <summary>
    /// Recursively drops forbidden keys (normalized substring match) from JSON
    /// objects and arrays, including JSON embedded in string values.
    /// Oversize, over-deep, or non-JSON input becomes <see cref="FailClosedPlaceholder"/>.
    /// </summary>
    public static string? StripForbiddenKeys(string? snapshot)
    {
        if (snapshot is null)
            return null;
        if (ExceedsInputSize(snapshot))
            return FailClosedPlaceholder;

        try
        {
            var node = JsonNode.Parse(snapshot, documentOptions: ParseOptions);
            var state = new SanitizeState();
            var cleaned = SanitizeNode(node, depth: 0, state);
            if (state.DepthExceeded)
                return FailClosedPlaceholder;
            return cleaned?.ToJsonString() ?? FailClosedPlaceholder;
        }
        catch (Exception)
        {
            return FailClosedPlaceholder;
        }
    }

    public static bool IsForbiddenKey(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        var normalized = NormalizeKey(name);
        if (normalized.Length == 0)
            return true;
        if (ContainsNonAsciiLetter(normalized))
            return true;
        if (normalized is "code" or "codes" or "key" or "pass" or "pin" or "auth")
            return true;
        if (normalized.EndsWith("code", StringComparison.Ordinal)
            || normalized.EndsWith("codes", StringComparison.Ordinal))
            return true;

        foreach (var fragment in ForbiddenFragments)
        {
            if (normalized.Contains(fragment, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    internal static string NormalizeKey(string key)
    {
        var folded = key.Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(folded.Length);
        foreach (var rune in folded.EnumerateRunes())
        {
            if (IsIgnorableRune(rune)
                || rune.Value is '_' or '-' or '.'
                || Rune.IsWhiteSpace(rune))
                continue;
            if (rune.Utf16SequenceLength == 1)
            {
                builder.Append(char.ToLowerInvariant(MapLookalike((char)rune.Value)));
                continue;
            }

            builder.Append(rune);
        }

        return builder.ToString();
    }

    private static bool ExceedsInputSize(string snapshot)
        => snapshot.Length > MaxInputUtf8Bytes
           || Encoding.UTF8.GetByteCount(snapshot) > MaxInputUtf8Bytes;

    private static JsonNode? SanitizeNode(JsonNode? node, int depth, SanitizeState state)
    {
        if (state.DepthExceeded || node is null)
            return node;

        switch (node)
        {
            case JsonObject obj:
                return SanitizeObject(obj, depth, state);

            case JsonArray array:
                return SanitizeArray(array, depth, state);

            case JsonValue value when value.TryGetValue<string>(out var text):
                return SanitizeStringValue(text, depth, state);

            default:
                return node;
        }
    }

    private static JsonNode SanitizeObject(JsonObject obj, int depth, SanitizeState state)
    {
        if (!TryEnter(depth, state))
            return obj;

        var next = depth + 1;
        foreach (var key in obj.Select(p => p.Key).ToList())
        {
            if (state.DepthExceeded)
                break;
            if (IsForbiddenKey(key))
            {
                obj.Remove(key);
                continue;
            }

            var cleaned = SanitizeNode(obj[key], next, state);
            if (!ReferenceEquals(cleaned, obj[key]))
                obj[key] = cleaned;
        }

        return obj;
    }

    private static JsonNode SanitizeArray(JsonArray array, int depth, SanitizeState state)
    {
        if (!TryEnter(depth, state))
            return array;

        var next = depth + 1;
        for (var i = 0; i < array.Count; i++)
        {
            if (state.DepthExceeded)
                break;

            var cleaned = SanitizeNode(array[i], next, state);
            if (!ReferenceEquals(cleaned, array[i]))
                array[i] = cleaned;
        }

        return array;
    }

    private static JsonNode? SanitizeStringValue(string text, int depth, SanitizeState state)
    {
        if (text.Length > MaxInputUtf8Bytes)
            return JsonValue.Create("[redacted]");

        var trimmed = text.Trim();
        if (LooksLikeSecretValue(trimmed))
            return JsonValue.Create("[redacted]");

        if (trimmed.Length > 0
            && trimmed[0] is '{' or '['
            && TryMatchBalanced(trimmed, 0, out var wholeEnd)
            && SkipWhiteSpace(trimmed.AsSpan(), wholeEnd) == trimmed.Length)
        {
            var promoted = TrySanitizeJsonSlice(trimmed, depth, state, promote: true);
            if (state.DepthExceeded)
                return JsonValue.Create("[redacted]");
            if (promoted is JsonNode node)
                return node;
            return JsonValue.Create("[redacted]");
        }

        var rewritten = RewriteFreeText(text, depth, state);
        if (state.DepthExceeded)
            return JsonValue.Create("[redacted]");
        return JsonValue.Create(rewritten);
    }

    private static bool TryEnter(int depth, SanitizeState state)
    {
        if (depth + 1 <= MaxDepth)
            return true;
        state.DepthExceeded = true;
        return false;
    }

    /// <summary>
    /// Finds <c>{...}</c> / <c>[...]</c> substrings, parses and strips each,
    /// or redacts the span if it is not JSON. Then redacts
    /// <c>forbidden-key [=: ] value</c> assignments. Linear, no backtracking regex.
    /// </summary>
    private static string RewriteFreeText(string text, int depth, SanitizeState state)
    {
        if (text.Length > MaxInputUtf8Bytes)
            return "[redacted]";

        var builder = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length && !state.DepthExceeded)
        {
            if (text[i] is '{' or '[')
            {
                if (!TryMatchBalanced(text, i, out var end))
                {
                    builder.Append("[redacted]");
                    break;
                }

                var slice = text[i..end];
                var cleaned = TrySanitizeJsonSlice(slice, depth, state, promote: false);
                builder.Append(cleaned as string ?? "[redacted]");
                i = end;
                continue;
            }

            builder.Append(text[i]);
            i++;
        }

        if (state.DepthExceeded)
            return "[redacted]";
        return RedactForbiddenAssignments(builder.ToString());
    }

    private static object? TrySanitizeJsonSlice(string slice, int depth, SanitizeState state, bool promote)
    {
        if (!TryEnter(depth, state))
            return promote ? null : "[redacted]";

        var embedDepth = depth + 1;
        var remaining = MaxDepth - embedDepth;
        if (remaining < 1)
        {
            state.DepthExceeded = true;
            return promote ? null : "[redacted]";
        }

        try
        {
            var embedded = JsonNode.Parse(
                slice,
                documentOptions: new JsonDocumentOptions { MaxDepth = remaining });
            var cleaned = SanitizeNode(embedded, embedDepth, state);
            if (state.DepthExceeded)
                return promote ? null : "[redacted]";
            if (promote)
                return cleaned;
            return cleaned?.ToJsonString() ?? "[redacted]";
        }
        catch (JsonException ex) when (IsMaxDepthException(ex))
        {
            state.DepthExceeded = true;
            return promote ? null : "[redacted]";
        }
        catch (Exception)
        {
            return promote ? null : "[redacted]";
        }
    }

    private static bool TryMatchBalanced(string text, int start, out int end)
    {
        end = start;
        if (start >= text.Length || text[start] is not ('{' or '['))
            return false;

        Span<char> stack = stackalloc char[MaxDepth + 1];
        var top = 0;
        stack[top++] = text[start] == '{' ? '}' : ']';
        var inString = false;
        var quote = '\0';
        var limit = Math.Min(text.Length, start + MaxInputUtf8Bytes);

        for (var i = start + 1; i < limit; i++)
        {
            var ch = text[i];
            if (inString)
            {
                if (ch == '\\' && i + 1 < limit)
                {
                    i++;
                    continue;
                }

                if (ch == quote)
                    inString = false;
                continue;
            }

            if (ch is '"' or '\'')
            {
                inString = true;
                quote = ch;
                continue;
            }

            if (ch is '{' or '[')
            {
                if (top >= stack.Length)
                    return false;
                stack[top++] = ch == '{' ? '}' : ']';
                continue;
            }

            if (ch is not ('}' or ']'))
                continue;
            if (top == 0 || stack[top - 1] != ch)
                return false;
            top--;
            if (top != 0)
                continue;
            end = i + 1;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Linear scan (no backtracking). Quotes never stop the scan: an unclosed
    /// quote is a normal character, and quoted prose is still searched for
    /// assignments. Separators are NFKC-normalized and %3D/%3A are decoded.
    /// The same pass also redacts Bearer/Basic/Digest/Token values and JWT-shaped words.
    /// A picture (<see cref="PictureLength"/>) counts as white space around a name, its separator and its
    /// value: beside one, no less is taken out than without it.
    /// </summary>
    private static string RedactForbiddenAssignments(string text)
    {
        if (text.Length > MaxInputUtf8Bytes)
            return "[redacted]";

        var span = text.AsSpan();
        var builder = new StringBuilder(text.Length);
        var i = 0;
        var copyFrom = 0;
        var longEnd = 0;
        while (i < text.Length)
        {
            if (!IsWordStart(text, i))
            {
                // By whole characters: an emoji is two chars, and there is no character at its second one.
                i += RuneLength(text, i);
                continue;
            }

            var nameStart = i;
            i += RuneLength(text, i);
            while (i < text.Length && IsWordContinue(text, i))
                i += RuneLength(text, i);
            var nameEnd = i;
            var name = span[nameStart..TrimmedNameEnd(text, nameStart, nameEnd)];

            // A name can run on over a keycap or an information sign: the whole of it is looked at too, once.
            if (nameStart >= longEnd)
            {
                longEnd = nameEnd;
                while (longEnd < text.Length && (IsWordContinue(text, longEnd) || IsSignInWord(text, longEnd)))
                    longEnd += RuneLength(text, longEnd);
                if (longEnd > nameEnd
                    && TryRedactAssignment(text, nameStart, longEnd, builder, ref copyFrom))
                {
                    // After a scheme's name the whole line goes.
                    if (IsAuthScheme(name))
                        copyFrom = ConsumeToEndOfLine(span, copyFrom);
                    i = copyFrom;
                    continue;
                }
            }

            if (IsAuthScheme(name))
            {
                var value = SkipWhiteSpaceAndPictures(text, nameEnd, out _);
                var afterScheme = SkipWhiteSpace(span, nameEnd);
                if (afterScheme == nameEnd)
                    afterScheme = value;
                if (afterScheme > nameEnd
                    && afterScheme < span.Length
                    && !TryReadSeparator(span, afterScheme, out _))
                {
                    if (IsRedactedPlaceholder(span, afterScheme))
                    {
                        i = afterScheme + 10;
                        continue;
                    }

                    var lineEnd = ConsumeToEndOfLine(span, value);
                    if (lineEnd > afterScheme)
                    {
                        builder.Append(text, copyFrom, afterScheme - copyFrom);
                        builder.Append("[redacted]");
                        copyFrom = lineEnd;
                        i = lineEnd;
                        continue;
                    }
                }
            }

            // The assignment first: it takes out the name, a token in it, and the value.
            if (TryRedactAssignment(text, nameStart, nameEnd, builder, ref copyFrom))
                i = copyFrom;
            else if (TryRedactJwtsInWord(text, name, nameStart, builder, ref copyFrom))
                i = nameEnd;
        }

        builder.Append(text, copyFrom, text.Length - copyFrom);
        return builder.ToString();
    }

    /// <summary>
    /// When a separator follows the name and the name is a forbidden one, takes out the name and its value
    /// and puts <paramref name="copyFrom"/> after them.
    /// </summary>
    private static bool TryRedactAssignment(string text, int nameStart, int nameEnd, StringBuilder builder, ref int copyFrom)
    {
        var span = text.AsSpan();
        var look = nameEnd;
        var closed = look < span.Length && span[look] is '"' or '\'';
        if (closed)
            look++;
        look = SkipWhiteSpaceAndPictures(text, look, out var picture);
        // The name's closing quote can come after the picture.
        if (picture && !closed && look < span.Length && span[look] is '"' or '\'')
            look = SkipWhiteSpaceAndPictures(text, look + 1, out _);

        if (!TryReadSeparator(span, look, out var afterSep)
            || !(IsForbiddenKey(text[nameStart..nameEnd])
                 || IsForbiddenKey(text[nameStart..TrimmedNameEnd(text, nameStart, nameEnd)])))
            return false;

        var valueEnd = ConsumeAssignmentValue(text, afterSep, nameStart);
        var redactFrom = nameStart;
        if (redactFrom > 0 && span[redactFrom - 1] is '"' or '\'')
            redactFrom--;
        builder.Append(text, copyFrom, redactFrom - copyFrom);
        builder.Append("[redacted]");
        copyFrom = valueEnd;
        return true;
    }

    /// <summary>
    /// True when the next token is '=', ':', '=>', '->', their NFKC equivalents, or
    /// percent-encoded <c>%3D</c>/<c>%3A</c> (any case).
    /// </summary>
    private static bool TryReadSeparator(ReadOnlySpan<char> span, int index, out int after)
    {
        after = index;
        if (index >= span.Length)
            return false;

        if (index + 1 < span.Length)
        {
            if (span[index] == '=' && span[index + 1] == '>')
            {
                after = index + 2;
                return true;
            }

            if (span[index] == '-' && span[index + 1] == '>')
            {
                after = index + 2;
                return true;
            }
        }

        if (index + 2 < span.Length
            && span[index] == '%'
            && char.ToUpperInvariant(span[index + 1]) == '3'
            && char.ToUpperInvariant(span[index + 2]) is 'D' or 'A')
        {
            after = index + 3;
            return true;
        }

        if (IsLookalikeColon(span[index]))
        {
            after = index + 1;
            return true;
        }

        // Half of a character outside the first plane (an emoji): none of them is a separator, and
        // half of one, like U+FFFE, cannot be normalized.
        if (char.IsSurrogate(span[index]) || span[index] == '\uFFFE')
            return false;

        var nfkc = span[index].ToString().Normalize(NormalizationForm.FormKC);
        if (nfkc is "=" or ":")
        {
            after = index + 1;
            return true;
        }

        return false;
    }

    private static int ConsumeAssignmentValue(string text, int index, int lineContextStart)
    {
        var span = text.AsSpan();
        index = SkipWhiteSpaceAndPictures(text, index, out var picture);
        if (index >= span.Length)
            return index;
        if (span[index] is '"' or '\'')
        {
            var quote = span[index++];
            var innerStart = index;
            while (index < span.Length)
            {
                if (span[index] == '\\' && index + 1 < span.Length)
                {
                    index += 2;
                    continue;
                }

                if (span[index] == quote)
                {
                    if (index + 1 < span.Length && span[index + 1] == quote)
                    {
                        index += 2;
                        continue;
                    }

                    var after = index + 1;
                    // Behind a picture the quotes need not hold the whole value: the line goes.
                    if (index == innerStart || picture)
                        return ConsumeUnquotedToLineEnd(span, after, lineContextStart);
                    return after;
                }

                index++;
            }

            return index;
        }

        return ConsumeUnquotedToLineEnd(span, index, lineContextStart);
    }

    private static int ConsumeUnquotedToLineEnd(ReadOnlySpan<char> span, int index, int lineContextStart)
    {
        var stopAtAmpersand = IsInsideUrlQuery(span, lineContextStart);
        while (index < span.Length && span[index] is not ('\n' or '\r'))
        {
            if (stopAtAmpersand && span[index] == '&')
                break;
            index++;
        }

        return index;
    }

    private static int ConsumeToEndOfLine(ReadOnlySpan<char> span, int index)
    {
        while (index < span.Length && span[index] is not ('\n' or '\r'))
            index++;
        return index;
    }

    /// <summary>
    /// True only when <paramref name="keyStart"/> sits in the same URL-query token
    /// as a preceding <c>?</c> (no whitespace between them).
    /// </summary>
    private static bool IsInsideUrlQuery(ReadOnlySpan<char> span, int keyStart)
    {
        for (var i = keyStart - 1; i >= 0; i--)
        {
            if (span[i] is '\n' or '\r' || char.IsWhiteSpace(span[i]))
                return false;
            if (span[i] == '?')
                return true;
        }

        return false;
    }

    private static int SkipWhiteSpace(ReadOnlySpan<char> span, int index)
    {
        while (index < span.Length && char.IsWhiteSpace(span[index]))
            index++;
        return index;
    }

    /// <summary>
    /// As <see cref="SkipWhiteSpace"/>, and over invisible characters and pictures. No word starts inside
    /// what is skipped, so no place is skipped for two words and the scan stays linear.
    /// </summary>
    private static int SkipWhiteSpaceAndPictures(string text, int index, out bool picture)
    {
        picture = false;
        while (index < text.Length)
        {
            var rune = Rune.GetRuneAt(text, index);
            if (Rune.IsWhiteSpace(rune) || IsIgnorableRune(rune))
            {
                index += rune.Utf16SequenceLength;
                continue;
            }

            // Some separators are signs outside ASCII too.
            var length = PictureLength(text, index);
            if (length == 0 || TryReadSeparator(text, index, out _))
                break;
            picture = true;
            index += length;
        }

        return index;
    }

    /// <summary>
    /// The length of the picture at <paramref name="index"/>, 0 when there is none: an emoji, or any other
    /// sign outside ASCII that is no letter, digit or punctuation mark. Three kinds of emoji are not told by
    /// that: a keycap (a digit, # or * with U+20E3), the information sign (a letter to Unicode) and a
    /// punctuation mark shown as a picture (U+FE0F after it). The joiners, the variation selectors and the
    /// marks of direction around one are invisible characters.
    /// </summary>
    private static int PictureLength(string text, int index)
    {
        var rune = Rune.GetRuneAt(text, index);
        var next = index + rune.Utf16SequenceLength;
        var shownAsPicture = next < text.Length && text[next] == '\uFE0F';
        if (rune.IsAscii)
        {
            if (!char.IsAsciiDigit(text[index]) && text[index] is not ('#' or '*'))
                return 0;
            if (shownAsPicture)
                next++;
            return next < text.Length && text[next] == '\u20E3' ? next + 1 - index : 0;
        }

        if (rune.Value == InformationSign)
            return 1;
        if (Rune.IsLetterOrDigit(rune) || (rune.IsBmp && Rune.IsPunctuation(rune) && !shownAsPicture))
            return 0;
        return rune.Utf16SequenceLength;
    }

    private const int InformationSign = 0x2139;

    /// <summary>
    /// Where the name in a word ends, without the invisible characters and the pictures at its end: a
    /// keycap begins with a digit, so the word runs on over it.
    /// </summary>
    private static int TrimmedNameEnd(string text, int start, int end)
    {
        while (end > start)
        {
            Rune.DecodeLastFromUtf16(text.AsSpan(start, end - start), out var rune, out var length);
            if (!IsIgnorableRune(rune) && PictureLength(text, end - length) == 0)
                break;
            end -= length;
        }

        return end;
    }

    private static bool IsWordStart(string text, int index)
    {
        var rune = Rune.GetRuneAt(text, index);
        return (Rune.IsLetter(rune) && rune.Value != InformationSign) || rune.Value == '_';
    }

    private static bool IsWordContinue(string text, int index)
    {
        if (text[index] == '-' && index + 1 < text.Length && text[index + 1] == '>')
            return false;
        if (IsLookalikeColon(text[index]))
            return false;
        var rune = Rune.GetRuneAt(text, index);
        // A keycap begins with a digit, and the information sign is a letter to Unicode.
        if (!IsIgnorableRune(rune) && PictureLength(text, index) > 0)
            return false;
        return Rune.IsLetterOrDigit(rune)
               || IsIgnorableRune(rune)
               || rune.Value is '_' or '-' or '.';
    }

    /// <summary>What <see cref="IsWordContinue"/> stops at inside a word: a keycap's digit, an information sign.</summary>
    private static bool IsSignInWord(string text, int index)
        => char.IsAsciiDigit(text[index]) || text[index] == InformationSign;

    private static bool IsLookalikeColon(char ch)
        => ch is '\uA789' or '\u02D0' or '\u2236';

    private static int RuneLength(string text, int index)
        => Rune.GetRuneAt(text, index).Utf16SequenceLength;

    private static bool IsAuthScheme(ReadOnlySpan<char> word)
        => word.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
           || word.Equals("Basic", StringComparison.OrdinalIgnoreCase)
           || word.Equals("Digest", StringComparison.OrdinalIgnoreCase)
           || word.Equals("Token", StringComparison.OrdinalIgnoreCase);

    private static bool IsRedactedPlaceholder(ReadOnlySpan<char> span, int index)
        => index + 10 <= span.Length
           && span.Slice(index, 10).Equals("[redacted]", StringComparison.Ordinal);

    private static bool IsIgnorableKeyChar(char ch)
    {
        var category = char.GetUnicodeCategory(ch);
        return category is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark
            or UnicodeCategory.Format;
    }

    private static bool IsIgnorableRune(Rune rune)
    {
        if (rune.Utf16SequenceLength == 1)
            return IsIgnorableKeyChar((char)rune.Value);
        var category = Rune.GetUnicodeCategory(rune);
        return category is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark
            or UnicodeCategory.Format;
    }

    private static bool ContainsNonAsciiLetter(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) && rune.Value > 0x7F)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Maps Cyrillic and Greek letters that impersonate Latin identifiers.
    /// Accents are already stripped by NFKD + combining-mark removal.
    /// </summary>
    private static char MapLookalike(char ch) => ch switch
    {
        'А' or 'Α' => 'A',
        'а' or 'α' => 'a',
        'В' or 'Β' => 'B',
        'в' or 'β' => 'b',
        'Е' or 'Ε' => 'E',
        'е' or 'ε' => 'e',
        'К' or 'Κ' => 'K',
        'к' or 'κ' => 'k',
        'М' or 'Μ' => 'M',
        'м' or 'μ' => 'm',
        'Н' or 'Η' => 'H',
        'н' or 'η' => 'h',
        'О' or 'Ο' => 'O',
        'о' or 'ο' => 'o',
        'Р' or 'Ρ' => 'P',
        'р' or 'ρ' => 'p',
        'С' => 'C',
        'с' => 'c',
        'Т' or 'Τ' => 'T',
        'т' or 'τ' => 't',
        'У' or 'Υ' => 'Y',
        'у' or 'υ' => 'y',
        'Х' or 'Χ' => 'X',
        'х' or 'χ' => 'x',
        'І' or 'Ι' => 'I',
        'і' or 'ι' => 'i',
        'Ј' => 'J',
        'ј' => 'j',
        'Ѕ' => 'S',
        'ѕ' => 's',
        'Ν' => 'N',
        'ν' => 'n',
        'Ζ' => 'Z',
        'ζ' => 'z',
        '0' => 'o',
        '1' => 'l',
        '5' => 's',
        _ => ch
    };

    private static bool LooksLikeSecretValue(string text)
        => LooksLikeJwt(text);

    /// <summary>
    /// Sentence punctuation only. A trailing <c>.</c> is an empty JWT segment
    /// (unsecured compact form) and must not be stripped before matching.
    /// </summary>
    private static ReadOnlySpan<char> TrimTrailingJwtPunct(ReadOnlySpan<char> text)
    {
        while (text.Length > 0 && text[^1] is '?' or '!' or ':')
            text = text[..^1];
        return text;
    }

    /// <summary>
    /// Redacts compact JWT/JWE prefixes inside an already-scanned word, then
    /// leaves the caller at <c>nameEnd</c>. Follow-up matches are tried only at
    /// the next <c>.</c> segment start. A failed follow-up stops; the leftover
    /// is never retried at every offset.
    /// </summary>
    private static bool TryRedactJwtsInWord(
        string text,
        ReadOnlySpan<char> word,
        int nameStart,
        StringBuilder builder,
        ref int copyFrom)
    {
        if (!TryMatchJwtPrefix(word, inWord: true, out var jwtStart, out var jwtLen) || jwtLen <= 0)
            return false;

        while (jwtLen > 0)
        {
            var redactFrom = nameStart + jwtStart;
            builder.Append(text, copyFrom, redactFrom - copyFrom);
            builder.Append("[redacted]");
            copyFrom = redactFrom + jwtLen;
            var next = SkipJwtDots(word, jwtStart + jwtLen);
            if (next >= word.Length
                || !TryMatchJwtPrefix(word[next..], inWord: true, out var relStart, out jwtLen))
                return true;
            jwtStart = next + relStart;
        }

        return true;
    }

    private static int SkipJwtDots(ReadOnlySpan<char> word, int offset)
    {
        while (offset < word.Length && word[offset] == '.')
            offset++;
        return offset;
    }

    private const int MaxJwtSegmentStarts = 8;
    private const int MaxJwtHeaderCandidates = 8;
    private const int MaxJwtHeaderDecodes = 16;

    /// <summary>
    /// Compact JWT (3) or JWE (5). Candidate starts are the span start and each
    /// <c>.</c> segment (capped). Inside a segment the header is tried as-is,
    /// at each reserved <c>eyJ</c>/<c>eyA</c> slot, then after each
    /// <c>-</c> <c>_</c> <c>=</c> <c>:</c>. A non-<c>eyJ</c> header must
    /// base64url-decode to JSON with <c>alg</c> or <c>enc</c>. Hitting a cap
    /// while <c>eyJ</c>/<c>eyA</c> remains fail-closes the remainder.
    /// </summary>
    private static bool TryMatchJwtPrefix(
        ReadOnlySpan<char> text,
        bool inWord,
        out int matchStart,
        out int matchLength)
    {
        matchStart = 0;
        matchLength = 0;
        if (text.Length < 4)
            return false;

        Span<int> starts = stackalloc int[MaxJwtSegmentStarts];
        var startCount = 0;
        var startsCapped = false;
        starts[startCount++] = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '.' || i + 1 >= text.Length)
                continue;
            if (startCount < MaxJwtSegmentStarts)
            {
                starts[startCount++] = i + 1;
                continue;
            }

            startsCapped = true;
            break;
        }

        var decodes = 0;
        var decodeCapped = false;
        var candidatesCapped = false;
        for (var s = 0; s < startCount; s++)
        {
            var segmentStart = starts[s];
            if (segmentStart >= text.Length || text[segmentStart] == '.')
                continue;

            var segmentEnd = text.Length;
            for (var i = segmentStart; i < text.Length; i++)
            {
                if (text[i] != '.')
                    continue;
                segmentEnd = i;
                break;
            }

            if (TryMatchJwtFromSegment(
                    text,
                    inWord,
                    segmentStart,
                    segmentEnd,
                    ref decodes,
                    ref decodeCapped,
                    ref candidatesCapped,
                    out matchStart,
                    out matchLength))
                return true;
        }

        if ((startsCapped || decodeCapped || candidatesCapped)
            && ContainsJwtMarker(text))
        {
            matchStart = 0;
            matchLength = text.Length;
            return true;
        }

        return false;
    }

    private static bool TryMatchJwtFromSegment(
        ReadOnlySpan<char> text,
        bool inWord,
        int segmentStart,
        int segmentEnd,
        ref int decodes,
        ref bool decodeCapped,
        ref bool candidatesCapped,
        out int matchStart,
        out int matchLength)
    {
        matchStart = 0;
        matchLength = 0;
        var first = text[segmentStart..segmentEnd];
        if (first.Length == 0)
            return false;

        Span<int> rel = stackalloc int[MaxJwtHeaderCandidates];
        var n = 0;
        AddJwtHeaderCandidate(rel, ref n, 0);
        for (var i = 0; i + 3 <= first.Length; i++)
        {
            if (first[i] != 'e'
                || first[i + 1] != 'y'
                || first[i + 2] is not ('J' or 'A'))
                continue;
            if (!AddJwtHeaderCandidate(rel, ref n, i))
            {
                candidatesCapped = true;
                break;
            }
        }

        for (var i = 0; i < first.Length && n < MaxJwtHeaderCandidates; i++)
        {
            if (first[i] is '-' or '_' or '=' or ':')
                AddJwtHeaderCandidate(rel, ref n, i + 1);
        }

        for (var c = 0; c < n; c++)
        {
            var headerAbs = segmentStart + rel[c];
            var header = text[headerAbs..segmentEnd];
            if (header.Length < 4)
                continue;

            var eyJ = header.StartsWith("eyJ", StringComparison.Ordinal);
            if (!eyJ && !HeaderHasAlgOrEnc(header, ref decodes, ref decodeCapped))
                continue;

            if (!TryParseJwtFrom(text[headerAbs..], inWord, eyJ, out matchLength))
                continue;

            matchStart = headerAbs;
            return true;
        }

        return false;
    }

    private static bool AddJwtHeaderCandidate(Span<int> rel, ref int n, int offset)
    {
        if (offset < 0)
            return true;
        if (n >= rel.Length)
            return false;
        for (var i = 0; i < n; i++)
        {
            if (rel[i] == offset)
                return true;
        }

        rel[n++] = offset;
        return true;
    }

    private static bool ContainsJwtMarker(ReadOnlySpan<char> text)
    {
        for (var i = 0; i + 3 <= text.Length; i++)
        {
            if (text[i] == 'e'
                && text[i + 1] == 'y'
                && text[i + 2] is 'J' or 'A')
                return true;
        }

        return false;
    }

    private static bool TryParseJwtFrom(ReadOnlySpan<char> text, bool inWord, bool eyJ, out int matchLength)
    {
        matchLength = 0;
        Span<int> ends = stackalloc int[6];
        Span<int> lengths = stackalloc int[6];
        var segments = 0;
        var start = 0;
        for (var i = 0; i <= text.Length && segments < 6; i++)
        {
            if (i < text.Length && text[i] != '.')
                continue;

            var length = i - start;
            if (length > 0 && !IsBase64Url(text.Slice(start, length)))
            {
                // In a word the signature ends where its alphabet does: an invisible mark can stand before a full stop.
                var run = 0;
                while (IsBase64Url(text.Slice(start + run, 1)))
                    run++;
                if (!inWord || segments < 2 || run == 0)
                    break;
                ends[segments] = start + run;
                lengths[segments] = run;
                segments++;
                break;
            }

            ends[segments] = i;
            lengths[segments] = length;
            segments++;
            start = i + 1;
        }

        if (segments < 3 || lengths[0] < 4)
            return false;

        var nextHeader = ends[2] + 1;
        if (segments >= 6
            && nextHeader + 2 < text.Length
            && text[nextHeader] == 'e'
            && text[nextHeader + 1] == 'y'
            && text[nextHeader + 2] is 'J' or 'A'
            && (HasStrictJwtParts(lengths, segments, count: 3)
                || (eyJ && lengths[1] > 0)))
        {
            matchLength = ends[2];
            return true;
        }

        if (HasStrictJwtParts(lengths, segments, count: 5))
        {
            matchLength = ends[4];
            return true;
        }

        if (HasStrictJwtParts(lengths, segments, count: 3))
        {
            matchLength = ends[2];
            return true;
        }

        if (!eyJ)
            return false;

        if (segments >= 5
            && lengths[2] > 0
            && lengths[3] > 0
            && lengths[4] > 0)
        {
            matchLength = ends[4];
            return true;
        }

        if (segments >= 3 && lengths[1] > 0)
        {
            matchLength = ends[2];
            return true;
        }

        return false;
    }

    private const int MaxJwtHeaderChars = 4096;

    private static bool HeaderHasAlgOrEnc(
        ReadOnlySpan<char> header,
        ref int decodes,
        ref bool decodeCapped)
    {
        if (header.Length < 4 || header.Length > MaxJwtHeaderChars)
            return false;
        if (!header.StartsWith("ey", StringComparison.Ordinal))
            return false;
        if (decodes >= MaxJwtHeaderDecodes)
        {
            decodeCapped = true;
            return false;
        }

        decodes++;

        var maxBytes = (header.Length + 3) / 4 * 3;
        Span<byte> bytes = maxBytes <= 512 ? stackalloc byte[512] : new byte[maxBytes];
        if (!TryDecodeBase64Url(header, bytes, out var written) || written == 0)
            return false;

        try
        {
            var node = JsonNode.Parse(bytes[..written]);
            return node is JsonObject obj
                   && (obj.ContainsKey("alg") || obj.ContainsKey("enc"));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryDecodeBase64Url(ReadOnlySpan<char> text, Span<byte> dest, out int written)
    {
        written = 0;
        var pad = (4 - (text.Length % 4)) % 4;
        Span<char> padded = stackalloc char[text.Length + pad];
        text.CopyTo(padded);
        for (var i = 0; i < text.Length; i++)
        {
            padded[i] = padded[i] switch
            {
                '-' => '+',
                '_' => '/',
                _ => padded[i]
            };
        }

        for (var i = 0; i < pad; i++)
            padded[text.Length + i] = '=';

        return Convert.TryFromBase64Chars(padded[..(text.Length + pad)], dest, out written);
    }

    private static bool HasStrictJwtParts(ReadOnlySpan<int> lengths, int segments, int count)
    {
        if (segments < count || lengths[0] < 4)
            return false;
        for (var i = 0; i < count; i++)
        {
            if (lengths[i] == 0)
                return false;
        }

        return true;
    }

    private static bool LooksLikeJwt(ReadOnlySpan<char> text)
    {
        text = TrimTrailingJwtPunct(text);
        return TryMatchJwtPrefix(text, inWord: false, out var start, out var len)
               && start + len == text.Length;
    }

    private static bool IsBase64Url(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
            return false;
        foreach (var ch in span)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))
                return false;
        }

        return true;
    }

    private static bool IsMaxDepthException(JsonException ex)
        => ex.Message.Contains("depth", StringComparison.OrdinalIgnoreCase)
           || ex.Message.Contains("MaxDepth", StringComparison.Ordinal);

    private static bool IsValidJson(string text)
    {
        try
        {
            JsonNode.Parse(text, documentOptions: ParseOptions);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private sealed class SanitizeState
    {
        public bool DepthExceeded;
    }
}
