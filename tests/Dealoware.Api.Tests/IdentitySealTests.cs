using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Application.Negotiations.Dtos;

namespace Dealoware.Api.Tests;

/// <summary>
/// Identity-seal leak-proof tests (Issue #7 + Stage B #42).
/// 
/// Verifies that Negotiation/Offer/public Participant responses expose opaque IDs only
/// and contain no contact PII (email, phone, address, etc.) BEFORE Accept.
/// 
/// Stage B (#42): After Accept, ContactEmail is shared to counterparty via
/// ShareOutbound grant. LoginEmail is NEVER shared.
/// 
/// Pre-Accept: No contact PII; IdentitySealed = true
/// Post-Accept: ContactEmail shared; IdentitySealed = false; LoginEmail never shared
/// </summary>
[Collection("WebAppTests")]
public class IdentitySealTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    private static readonly string[] ForbiddenFieldNames = new[]
    {
        "email", "phone", "telephone", "mobile", "address", "street",
        "city", "zip", "zipcode", "postalcode", "postal_code",
        "contact", "contactinfo", "contact_info", "contactdetails",
        "firstname", "first_name", "lastname", "last_name", "fullname", "full_name",
        "ssn", "socialsecurity", "social_security", "taxid", "tax_id"
    };

    private static readonly Regex EmailPattern = new(
        @"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}",
        RegexOptions.Compiled);

    private static readonly Regex PhonePattern = new(
        @"(?<![a-fA-F0-9-])(\+?1?[-.\s]?)?\(?\d{3}\)?[-.\s]?\d{3}[-.\s]?\d{4}(?![a-fA-F0-9-])",
        RegexOptions.Compiled);
    
    private static readonly Regex GuidPattern = new(
        @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    public IdentitySealTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private async Task<(HttpClient Client, string Sub, string ApiKey)> CreateAuthenticatedClientAsync(string suffix)
    {
        var client = _factory.CreateClient();
        var registerResponse = await client.PostAsJsonAsync("/auth/register",
            new RegisterRequest { DisplayName = $"participant-{suffix}" });
        var participant = await registerResponse.Content.ReadFromJsonAsync<RegisterResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {participant!.ApiKey}");
        return (client, participant.Sub, participant.ApiKey);
    }

    private static CreateArtifactRequest CreateArtifactRequest(string intent) => new()
    {
        Entities = new List<CreateSubjectEntityDto>
        {
            new() { Name = "Test Item", Description = "A negotiable item" }
        },
        Intent = intent
    };

    private static void AssertNoContactPiiInJson(string json, string context)
    {
        var lowerJson = json.ToLowerInvariant();

        foreach (var forbidden in ForbiddenFieldNames)
        {
            Assert.DoesNotContain($"\"{forbidden}\"", lowerJson, StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(EmailPattern.IsMatch(json),
            $"Email pattern detected in {context}: {json}");

        var jsonWithoutGuids = GuidPattern.Replace(json, "GUID_PLACEHOLDER");
        Assert.False(PhonePattern.IsMatch(jsonWithoutGuids),
            $"Phone pattern detected in {context}: {json}");
    }

    /// <summary>
    /// T63f (T63-28): a party's <c>GET /negotiations/{id}/strategy</c> on a negotiation where the
    /// party named no strategy and has no copy of its own: the start's platform default copy of the
    /// party's own side (a <c>sell</c> listing: <c>sale</c>), which applies, the setting and the
    /// party's goal as before; nothing else.
    /// </summary>
    private static void AssertOwnPlatformDefaultRead(string json, Guid negotiation, string context)
    {
        var root = JsonDocument.Parse(json).RootElement;
        Assert.Equal(["negotiationId", "attached", "applies", "everyAcceptWaits", "goal"], root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(negotiation, root.GetProperty("negotiationId").GetGuid());
        var attached = root.GetProperty("attached");
        Assert.True(attached.ValueKind == JsonValueKind.Object, context);
        Assert.Equal("""{"kind":"platform","type":"sale"}""", attached.GetProperty("copiedFrom").GetProperty("default").GetRawText());
        Assert.Equal(JsonValueKind.Null, attached.GetProperty("copiedFrom").GetProperty("listingCopyId").ValueKind);
        Assert.Equal(attached.GetProperty("copyId").GetGuid(), root.GetProperty("applies").GetProperty("copyId").GetGuid());
        Assert.True(root.GetProperty("everyAcceptWaits").GetBoolean());
        Assert.Equal("""{"goal":"fair-value","picked":false}""", root.GetProperty("goal").GetRawText());
    }

    private static void AssertIdentitySealedFlag(string json, string context)
    {
        Assert.Contains("\"identitySealed\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"identitySealed\":true", json.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
    }

    #region Create Negotiation - Leak-Proof Tests

    [Fact]
    public async Task CreateNegotiation_Response_NoContactPii_IdentitySealed()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-create-a-{Guid.NewGuid()}");
        var (clientB, _, _) = await CreateAuthenticatedClientAsync($"seal-create-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        // T12: the buyer starts from the seller's listing.
        var response = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json, "CreateNegotiation response");
        AssertIdentitySealedFlag(json, "CreateNegotiation response");

        var negotiation = JsonSerializer.Deserialize<NegotiationResponse>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.True(negotiation!.IdentitySealed);
        Assert.StartsWith("participant:", negotiation.PartyAParticipantId);
        Assert.StartsWith("participant:", negotiation.PartyBParticipantId);
    }

    #endregion

    #region Get Negotiation - Leak-Proof Tests (Both Parties)

    [Fact]
    public async Task GetNegotiation_BothParties_NoContactPii_IdentitySealed()
    {
        var (clientA, subA, _) = await CreateAuthenticatedClientAsync($"seal-get-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-get-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var createResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        var responseA = await clientA.GetAsync($"/negotiations/{created!.Id}");
        var jsonA = await responseA.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(jsonA, "GetNegotiation as PartyA");
        AssertIdentitySealedFlag(jsonA, "GetNegotiation as PartyA");

        var responseB = await clientB.GetAsync($"/negotiations/{created.Id}");
        var jsonB = await responseB.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(jsonB, "GetNegotiation as PartyB");
        AssertIdentitySealedFlag(jsonB, "GetNegotiation as PartyB");
    }

    #endregion

    #region Place Offer - Leak-Proof Tests

    [Fact]
    public async Task PlaceOffer_Response_NoContactPii_IdentitySealed()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-offer-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-offer-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        var offerResponse = await clientA.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD", Terms = "Cash payment" });

        Assert.Equal(HttpStatusCode.Created, offerResponse.StatusCode);
        var json = await offerResponse.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json, "PlaceOffer response");
        AssertIdentitySealedFlag(json, "PlaceOffer response");

        var offer = JsonSerializer.Deserialize<OfferResponse>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.True(offer!.IdentitySealed);
    }

    [Fact]
    public async Task GetNegotiationWithOffers_NoContactPii_AllIdentitySealed()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-offers-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-offers-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        await clientA.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD" });
        await clientB.PostAsJsonAsync($"/negotiations/{negotiation.Id}/offers",
            new CreateOfferRequest { Amount = 900m, Currency = "USD" });

        var getResponse = await clientA.GetAsync($"/negotiations/{negotiation.Id}");
        var json = await getResponse.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json, "GetNegotiation with offers");

        var neg = JsonSerializer.Deserialize<NegotiationResponse>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.True(neg!.IdentitySealed);
        Assert.NotNull(neg.Offers);
        Assert.All(neg.Offers, o => Assert.True(o.IdentitySealed));
    }

    #endregion

    #region Accept Offer - Stage B Contact on Accept (#42)

    /// <summary>
    /// Stage B (#42): Accept response includes counterparty ContactEmail.
    /// IdentitySealed becomes false when contact is shared.
    /// LoginEmail is NEVER included.
    /// </summary>
    [Fact]
    public async Task AcceptOffer_Response_ContactEmailShared_IdentitySealedFalse_Stage42()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-accept-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-accept-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        var offerResponse = await clientA.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD", Terms = "Standard terms" });
        var offer = await offerResponse.Content.ReadFromJsonAsync<OfferResponse>();

        var acceptResponse = await clientB.PostAsync($"/offers/{offer!.Id}/accept", null);
        Assert.Equal(HttpStatusCode.OK, acceptResponse.StatusCode);

        var json = await acceptResponse.Content.ReadAsStringAsync();
        
        Assert.Contains("\"identitySealed\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"identitySealed\":false", json.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"includesContactEmail\"", json, StringComparison.OrdinalIgnoreCase);
        
        Assert.DoesNotContain("loginEmail", json, StringComparison.OrdinalIgnoreCase);

        var accepted = JsonSerializer.Deserialize<AcceptOfferResponse>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Equal("Accepted", accepted!.Status);
        Assert.False(accepted.IdentitySealed);
        Assert.True(accepted.IncludesContactEmail);
    }

    /// <summary>
    /// T14 (E4.3): a later read of the agreed negotiation releases contact to both
    /// parties. With no contact email stored, the read is unsealed and carries no
    /// address. Login email is never included.
    /// </summary>
    [Fact]
    public async Task AcceptOffer_SubsequentGet_ReleasesContact_NoLoginEmail()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-accept-get-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-accept-get-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        var offerResponse = await clientA.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD" });
        var offer = await offerResponse.Content.ReadFromJsonAsync<OfferResponse>();

        await clientB.PostAsync($"/offers/{offer!.Id}/accept", null);

        foreach (var client in new[] { clientA, clientB })
        {
            var getResponse = await client.GetAsync($"/negotiations/{negotiation.Id}");
            var json = await getResponse.Content.ReadAsStringAsync();
            AssertNoContactPiiInJson(json, "GET after accept");
            Assert.DoesNotContain("loginEmail", json, StringComparison.OrdinalIgnoreCase);
            var read = JsonSerializer.Deserialize<NegotiationResponse>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            Assert.False(read!.IdentitySealed);
            Assert.True(read.IncludesContactEmail);
            Assert.Null(read.CounterpartyContactEmail);
        }
    }

    #endregion

    #region Decline Offer - Leak-Proof Tests

    [Fact]
    public async Task DeclineOffer_Response_NoContactPii_StateOnly_IdentitySealed()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-decline-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-decline-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        var offerResponse = await clientA.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD" });
        var offer = await offerResponse.Content.ReadFromJsonAsync<OfferResponse>();

        var declineResponse = await clientB.PostAsync($"/offers/{offer!.Id}/decline", null);
        Assert.Equal(HttpStatusCode.OK, declineResponse.StatusCode);

        var json = await declineResponse.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json, "DeclineOffer response");
        AssertIdentitySealedFlag(json, "DeclineOffer response");

        var declined = JsonSerializer.Deserialize<OfferResponse>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Equal("Declined", declined!.Status);
        Assert.True(declined.IdentitySealed);
    }

    #endregion

    #region Counter Offer - Leak-Proof Tests

    [Fact]
    public async Task CounterOffer_Response_NoContactPii_StateOnly_IdentitySealed()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-counter-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-counter-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        var offerResponse = await clientA.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD" });
        var offer = await offerResponse.Content.ReadFromJsonAsync<OfferResponse>();

        var counterResponse = await clientB.PostAsJsonAsync($"/offers/{offer!.Id}/counter",
            new CounterOfferRequest { Amount = 800m, Currency = "USD", Terms = "Counter terms" });

        Assert.Equal(HttpStatusCode.Created, counterResponse.StatusCode);
        var json = await counterResponse.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json, "CounterOffer response");
        AssertIdentitySealedFlag(json, "CounterOffer response");

        var counter = JsonSerializer.Deserialize<OfferResponse>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Equal("Open", counter!.Status);
        Assert.True(counter.IdentitySealed);
    }

    #endregion

    #region Close Negotiation - Leak-Proof Tests

    [Fact]
    public async Task CloseNegotiation_Response_NoContactPii_StateOnly_IdentitySealed()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-close-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-close-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        await clientA.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD" });

        var closeResponse = await clientA.PostAsync($"/negotiations/{negotiation.Id}/close", null);
        Assert.Equal(HttpStatusCode.OK, closeResponse.StatusCode);

        var json = await closeResponse.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json, "CloseNegotiation response");
        AssertIdentitySealedFlag(json, "CloseNegotiation response");

        var closed = JsonSerializer.Deserialize<NegotiationResponse>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Equal("Closed", closed!.Status);
        Assert.True(closed.IdentitySealed);
        if (closed.Offers != null)
        {
            Assert.All(closed.Offers, o => Assert.True(o.IdentitySealed));
        }
    }

    #endregion

    #region Full Negotiation Flow - End-to-End Leak-Proof Test (Stage B #42)

    /// <summary>
    /// Stage B (#42): Full negotiation flow with contact on accept.
    /// Pre-Accept: No contact PII; IdentitySealed = true
    /// Accept response: ContactEmail shared; IdentitySealed = false; LoginEmail never
    /// Post-Accept GET: contact released to both parties; login email never
    /// </summary>
    [Fact]
    public async Task FullNegotiationFlow_ContactOnAccept_Stage42()
    {
        var (clientA, subA, _) = await CreateAuthenticatedClientAsync($"seal-e2e-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-e2e-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var json1 = await negResponse.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json1, "Step 1: Create negotiation");
        AssertIdentitySealedFlag(json1, "Step 1: Create negotiation");
        var negotiation = JsonSerializer.Deserialize<NegotiationResponse>(json1,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        var offer1Response = await clientA.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD", Terms = "Initial offer" });
        var json2 = await offer1Response.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json2, "Step 2: Place first offer");
        AssertIdentitySealedFlag(json2, "Step 2: Place first offer");
        var offer1 = JsonSerializer.Deserialize<OfferResponse>(json2,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        var counterResponse = await clientB.PostAsJsonAsync($"/offers/{offer1!.Id}/counter",
            new CounterOfferRequest { Amount = 800m, Currency = "USD", Terms = "Counter proposal" });
        var json3 = await counterResponse.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json3, "Step 3: Counter offer");
        AssertIdentitySealedFlag(json3, "Step 3: Counter offer");
        var counter = JsonSerializer.Deserialize<OfferResponse>(json3,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        var acceptResponse = await clientA.PostAsync($"/offers/{counter!.Id}/accept", null);
        var json4 = await acceptResponse.Content.ReadAsStringAsync();
        
        Assert.Contains("\"identitySealed\":false", json4.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("loginEmail", json4, StringComparison.OrdinalIgnoreCase);
        var acceptResult = JsonSerializer.Deserialize<AcceptOfferResponse>(json4,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.False(acceptResult!.IdentitySealed);
        Assert.Equal("Accepted", acceptResult.Status);

        var finalGetA = await clientA.GetAsync($"/negotiations/{negotiation.Id}");
        var json5a = await finalGetA.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json5a, "Step 5a: Final GET as PartyA");
        Assert.DoesNotContain("loginEmail", json5a, StringComparison.OrdinalIgnoreCase);

        var finalGetB = await clientB.GetAsync($"/negotiations/{negotiation.Id}");
        var json5b = await finalGetB.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json5b, "Step 5b: Final GET as PartyB");
        Assert.DoesNotContain("loginEmail", json5b, StringComparison.OrdinalIgnoreCase);

        var finalNeg = JsonSerializer.Deserialize<NegotiationResponse>(json5a,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.False(finalNeg!.IdentitySealed);
        Assert.True(finalNeg.IncludesContactEmail);
        Assert.NotNull(finalNeg.Offers);
        Assert.Contains(finalNeg.Offers, o => o.Status == "Accepted" && !o.IdentitySealed && o.IncludesContactEmail);
        Assert.Contains(finalNeg.Offers, o => o.Status != "Accepted" && o.IdentitySealed && !o.IncludesContactEmail);
    }

    #endregion

    #region Terms Field Validation - No PII Smuggling

    [Fact]
    public async Task OfferTerms_NoContactInfoSmuggled()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-terms-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-terms-b-{Guid.NewGuid()}");

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        var offerResponse = await clientA.PostAsJsonAsync($"/negotiations/{negotiation!.Id}/offers",
            new CreateOfferRequest
            {
                Amount = 1000m,
                Currency = "USD",
                Terms = "Delivery within 7 days. Payment on receipt."
            });

        var json = await offerResponse.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json, "Offer with valid terms");

        var getResponse = await clientA.GetAsync($"/negotiations/{negotiation.Id}");
        var getJson = await getResponse.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(getJson, "GET negotiation with valid terms");
    }

    #endregion

    #region Participant ID Format Verification

    [Fact]
    public async Task ParticipantIds_AreOpaqueFormat()
    {
        var (clientA, subA, _) = await CreateAuthenticatedClientAsync($"seal-opaque-a-{Guid.NewGuid()}");
        var (clientB, subB, _) = await CreateAuthenticatedClientAsync($"seal-opaque-b-{Guid.NewGuid()}");

        Assert.StartsWith("participant:", subA);
        Assert.StartsWith("participant:", subB);
        Assert.True(Guid.TryParse(subA.Replace("participant:", ""), out _));
        Assert.True(Guid.TryParse(subB.Replace("participant:", ""), out _));

        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();

        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>();

        // T12 (spec §12, rule 3): the seller, the owner, is party B.
        Assert.Equal(subA, negotiation!.PartyBParticipantId);
        Assert.Equal(subB, negotiation.PartyAParticipantId);

        var offerResponse = await clientA.PostAsJsonAsync($"/negotiations/{negotiation.Id}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD" });
        var offer = await offerResponse.Content.ReadFromJsonAsync<OfferResponse>();

        Assert.Equal(subA, offer!.FromParticipantId);
        Assert.Equal(subB, offer.ToParticipantId);
    }

    #endregion

    #region T20-21 - The Platform's marks, bots and passes stay sealed before an accept

    /// <summary>
    /// T20-21 (S7, task document 2.7): under the verified-email rule, with both parties marked, a
    /// party acting through a bot and the other through a pass, the start, the offer and the reads
    /// before an accept hold no email, no verified member, no bot ID and no pass. T28: but each
    /// party's read holds its own email, once, as <c>myContactEmail</c>.
    /// </summary>
    [Fact]
    public async Task T20_21_UnderTheRule_BeforeAnAccept_NoMarkBotOrPassInAnyAnswer()
    {
        await using var host = new PlatformTestHost();
        var ownerEmail = PlatformTestSupport.NewEmail();
        var buyerEmail = PlatformTestSupport.NewEmail();
        var (ownerSub, _) = await PlatformTestSupport.CreateParticipantAsync(host, email: ownerEmail);
        var ownerBot = await PlatformTestSupport.CreateBotAsync(host, ownerSub);
        using var owner = PlatformTestSupport.KeyClient(host, ownerBot.ApiKey);
        var (buyerSub, _) = await PlatformTestSupport.CreateParticipantAsync(host, email: buyerEmail);
        var pass = await PlatformTestSupport.IssuePassAsync(host, buyerSub, PlatformTestSupport.NewSession());

        var listing = await ListingTestHarness.CreateIdAsync(owner);
        var answers = new List<(string Context, string Json)>();
        string negotiation;
        using (var start = await PlatformTestSupport.WithPassAsync(host, pass, HttpMethod.Post, "/negotiations",
                   new { artifactId = listing, callerIntent = "buy", startsAt = (DateTimeOffset?)null, endsAt = (DateTimeOffset?)null }))
        {
            var json = await start.Content.ReadAsStringAsync();
            Assert.True(start.StatusCode == HttpStatusCode.Created, json);
            answers.Add(("start", json));
            negotiation = JsonDocument.Parse(json).RootElement.GetProperty("id").GetString()!;
        }

        using (var place = await owner.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
                   new CreateOfferRequest { Amount = 900m, Currency = "USD" }))
            answers.Add(("offer", await place.Content.ReadAsStringAsync()));
        using (var asOwner = await owner.GetAsync($"/negotiations/{negotiation}"))
            answers.Add(("owner's read", WithoutTheReadersOwn(await asOwner.Content.ReadAsStringAsync(), ownerEmail)));
        using (var asBuyer = await PlatformTestSupport.WithPassAsync(host, pass, HttpMethod.Get, $"/negotiations/{negotiation}"))
            answers.Add(("buyer's read", WithoutTheReadersOwn(await asBuyer.Content.ReadAsStringAsync(), buyerEmail)));

        foreach (var (context, json) in answers)
        {
            AssertNoContactPiiInJson(json, context);
            AssertIdentitySealedFlag(json, context);
            Assert.DoesNotContain("myContactEmail", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("verified", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(ownerBot.BotId.ToString(), json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("botId", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(pass, json, StringComparison.Ordinal);
        }

        static string WithoutTheReadersOwn(string json, string email)
        {
            var own = $",\"myContactEmail\":\"{email}\"";
            Assert.Contains(own, json, StringComparison.Ordinal);
            return json.Remove(json.IndexOf(own, StringComparison.Ordinal), own.Length);
        }
    }

    #endregion

    #region T21-22 - Strategies and their copies stay with their owner, before and after an accept

    /// <summary>
    /// T21-22 (S7, task document 4.4): both parties keep an original and a copy on their side of
    /// the negotiation, the owner one on the listing too. The start, the offer, each party's read
    /// and the accept hold no strategy member and none of the other side's original or copy IDs,
    /// names or bodies; before the accept every answer stays sealed.
    /// </summary>
    [Fact]
    public async Task T21_22_BothSidesWithCopies_NoAnswerHoldsAStrategy_BeforeOrAfterAnAccept()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-plans-a-{Guid.NewGuid()}");
        var (clientB, _, _) = await CreateAuthenticatedClientAsync($"seal-plans-b-{Guid.NewGuid()}");
        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();
        var negResponse = await NegotiationStartHelper.StartAsync(clientB, artifact!.Id, "buy");
        Assert.Equal(HttpStatusCode.Created, negResponse.StatusCode);
        var negotiation = (await negResponse.Content.ReadFromJsonAsync<NegotiationResponse>())!.Id;

        // Each side's secrets: its originals' and copies' IDs, names and bodies.
        var secrets = new Dictionary<HttpClient, List<string>> { [clientA] = [], [clientB] = [] };
        async Task<Guid> KeepAsync(HttpClient client, string target, string text)
        {
            var id = await StrategyTestSupport.CreateIdAsync(client, JsonSerializer.Serialize(new { name = $"Sealed name {text}", strategyBody = $"Sealed body {text}" }));
            var copy = await StrategyTestSupport.AttachOkAsync(client, target, id);
            var copyId = copy.GetProperty("copyId").GetGuid();
            secrets[client].AddRange([id.ToString(), copyId.ToString(), $"Sealed name {text}", $"Sealed body {text}"]);
            return copyId;
        }

        await KeepAsync(clientA, StrategyTestSupport.OnListing(artifact.Id), "owner listing");
        // Each side's copy on the negotiation, which its own strategy read names.
        var negotiationCopies = new Dictionary<HttpClient, Guid>
        {
            [clientA] = await KeepAsync(clientA, StrategyTestSupport.OnNegotiation(negotiation), "owner side"),
            [clientB] = await KeepAsync(clientB, StrategyTestSupport.OnNegotiation(negotiation), "buyer side")
        };

        var answers = new List<(string Context, string Json, bool Sealed)>();
        async Task<string> AddAsync(string context, Task<HttpResponseMessage> sending, bool isSealed)
        {
            using var response = await sending;
            var json = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{context}: {(int)response.StatusCode} {json}");
            answers.Add((context, json, isSealed));
            return json;
        }

        var offerJson = await AddAsync("offer", clientA.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD" }), isSealed: true);
        var offer = JsonDocument.Parse(offerJson).RootElement.GetProperty("id").GetGuid();
        await AddAsync("owner's read", clientA.GetAsync($"/negotiations/{negotiation}"), isSealed: true);
        await AddAsync("buyer's read", clientB.GetAsync($"/negotiations/{negotiation}"), isSealed: true);
        await AddAsync("accept", clientB.PostAsync($"/offers/{offer}/accept", null), isSealed: false);
        await AddAsync("owner's read after", clientA.GetAsync($"/negotiations/{negotiation}"), isSealed: false);
        await AddAsync("buyer's read after", clientB.GetAsync($"/negotiations/{negotiation}"), isSealed: false);

        foreach (var (context, json, isSealed) in answers)
        {
            if (isSealed)
            {
                AssertNoContactPiiInJson(json, context);
                AssertIdentitySealedFlag(json, context);
            }

            Assert.DoesNotContain("strateg", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("guardrail", json, StringComparison.OrdinalIgnoreCase);
            foreach (var secret in secrets.Values.SelectMany(s => s))
                Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        }

        // Each party's own strategy read names its own copy only.
        foreach (var (client, other) in new[] { (clientA, clientB), (clientB, clientA) })
        {
            var own = (await StrategyTestSupport.ReadTargetAsync(client, StrategyTestSupport.OnNegotiation(negotiation))).GetRawText();
            Assert.Contains(negotiationCopies[client].ToString(), own, StringComparison.OrdinalIgnoreCase);
            foreach (var secret in secrets[other])
                Assert.DoesNotContain(secret, own, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// T62-11 (S7, task document 4.3): the owner's listing copy attached before the start, so the
    /// start copies it to the owner's side. The start's answer, the offer, each party's read and
    /// the accept hold no strategy member and none of the owner's original, listing copy or start
    /// copy IDs, names or bodies; the buyer's own strategy read holds none of them either.
    /// </summary>
    [Fact]
    public async Task T62_11_TheOwnersStartCopy_NoAnswerHoldsIt_BeforeOrAfterAnAccept()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-start-a-{Guid.NewGuid()}");
        var (clientB, _, _) = await CreateAuthenticatedClientAsync($"seal-start-b-{Guid.NewGuid()}");
        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();
        var original = await StrategyTestSupport.CreateIdAsync(clientA, JsonSerializer.Serialize(new { name = "Sealed name owner start", strategyBody = "Sealed body owner start" }));
        var listingCopy = (await StrategyTestSupport.AttachOkAsync(clientA, StrategyTestSupport.OnListing(artifact!.Id), original)).GetProperty("copyId").GetGuid();

        var answers = new List<(string Context, string Json, bool Sealed)>();
        async Task<string> AddAsync(string context, Task<HttpResponseMessage> sending, bool isSealed)
        {
            using var response = await sending;
            var json = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{context}: {(int)response.StatusCode} {json}");
            answers.Add((context, json, isSealed));
            return json;
        }

        var startJson = await AddAsync("start", NegotiationStartHelper.StartAsync(clientB, artifact.Id, "buy"), isSealed: true);
        var negotiation = JsonDocument.Parse(startJson).RootElement.GetProperty("id").GetGuid();
        var startCopy = (await StrategyTestSupport.ReadTargetAsync(clientA, StrategyTestSupport.OnNegotiation(negotiation))).GetProperty("attached");
        Assert.Equal(listingCopy, startCopy.GetProperty("copiedFrom").GetProperty("listingCopyId").GetGuid());
        var secrets = new[]
        {
            original.ToString(), listingCopy.ToString(), startCopy.GetProperty("copyId").GetGuid().ToString(),
            "Sealed name owner start", "Sealed body owner start"
        };

        var offerJson = await AddAsync("offer", clientA.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD" }), isSealed: true);
        var offer = JsonDocument.Parse(offerJson).RootElement.GetProperty("id").GetGuid();
        await AddAsync("owner's read", clientA.GetAsync($"/negotiations/{negotiation}"), isSealed: true);
        await AddAsync("buyer's read", clientB.GetAsync($"/negotiations/{negotiation}"), isSealed: true);
        await AddAsync("buyer's strategy read", clientB.GetAsync(StrategyTestSupport.OnNegotiation(negotiation)), isSealed: false);
        await AddAsync("accept", clientB.PostAsync($"/offers/{offer}/accept", null), isSealed: false);
        await AddAsync("owner's read after", clientA.GetAsync($"/negotiations/{negotiation}"), isSealed: false);
        await AddAsync("buyer's read after", clientB.GetAsync($"/negotiations/{negotiation}"), isSealed: false);
        await AddAsync("buyer's strategy read after", clientB.GetAsync(StrategyTestSupport.OnNegotiation(negotiation)), isSealed: false);

        foreach (var (context, json, isSealed) in answers)
        {
            if (isSealed)
            {
                AssertNoContactPiiInJson(json, context);
                AssertIdentitySealedFlag(json, context);
            }

            if (!context.Contains("strategy read", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("strateg", json, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("guardrail", json, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                // T22f (3.5, question 9 (a)): the GET copy answer gains everyAcceptWaits, true with the setting's row missing.
                // T63d (T63-28): and the caller's own side's goal, fair-value not picked with no goal row.
                // T63f (T63-28): the reader's own side now has its platform default copy from the start;
                // the other side's copy is never in it (the secrets below).
                AssertOwnPlatformDefaultRead(json, negotiation, context);
            }

            foreach (var secret in secrets)
                Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// T62-11 (S7, task document 2.4, 4.3), T62b: the buyer names an original at the start, so the
    /// buyer's side gets a copy of it. The start's answer, the offer, each party's read and the
    /// accept hold no strategy member and none of the buyer's original or copy IDs, names or
    /// bodies; the owner's own strategy read holds none of them either.
    /// </summary>
    [Fact]
    public async Task T62_11_TheBuyersChosenCopy_NoAnswerHoldsIt_BeforeOrAfterAnAccept()
    {
        var (clientA, _, _) = await CreateAuthenticatedClientAsync($"seal-chosen-a-{Guid.NewGuid()}");
        var (clientB, _, _) = await CreateAuthenticatedClientAsync($"seal-chosen-b-{Guid.NewGuid()}");
        var artifactResponse = await clientA.PostAsJsonAsync("/artifacts", CreateArtifactRequest("sell"));
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();
        var original = await StrategyTestSupport.CreateIdAsync(clientB, JsonSerializer.Serialize(new { name = "Sealed name buyer chosen", strategyBody = "Sealed body buyer chosen" }));

        var answers = new List<(string Context, string Json, bool Sealed)>();
        async Task<string> AddAsync(string context, Task<HttpResponseMessage> sending, bool isSealed)
        {
            using var response = await sending;
            var json = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{context}: {(int)response.StatusCode} {json}");
            answers.Add((context, json, isSealed));
            return json;
        }

        var startJson = await AddAsync("start", NegotiationStartHelper.StartWithStrategyAsync(clientB, artifact!.Id, original, StrategyTestSupport.NeutralParameters(original)), isSealed: true);
        var negotiation = JsonDocument.Parse(startJson).RootElement.GetProperty("id").GetGuid();
        var chosen = (await StrategyTestSupport.ReadTargetAsync(clientB, StrategyTestSupport.OnNegotiation(negotiation))).GetProperty("attached");
        Assert.Equal(original, chosen.GetProperty("copiedFrom").GetProperty("strategyId").GetGuid());
        var secrets = new[]
        {
            original.ToString(), chosen.GetProperty("copyId").GetGuid().ToString(), "Sealed name buyer chosen", "Sealed body buyer chosen"
        };

        var offerJson = await AddAsync("offer", clientA.PostAsJsonAsync($"/negotiations/{negotiation}/offers",
            new CreateOfferRequest { Amount = 1000m, Currency = "USD" }), isSealed: true);
        var offer = JsonDocument.Parse(offerJson).RootElement.GetProperty("id").GetGuid();
        await AddAsync("owner's read", clientA.GetAsync($"/negotiations/{negotiation}"), isSealed: true);
        await AddAsync("buyer's read", clientB.GetAsync($"/negotiations/{negotiation}"), isSealed: true);
        await AddAsync("owner's strategy read", clientA.GetAsync(StrategyTestSupport.OnNegotiation(negotiation)), isSealed: false);
        await AddAsync("accept", clientB.PostAsync($"/offers/{offer}/accept", null), isSealed: false);
        await AddAsync("owner's read after", clientA.GetAsync($"/negotiations/{negotiation}"), isSealed: false);
        await AddAsync("buyer's read after", clientB.GetAsync($"/negotiations/{negotiation}"), isSealed: false);
        await AddAsync("owner's strategy read after", clientA.GetAsync(StrategyTestSupport.OnNegotiation(negotiation)), isSealed: false);

        foreach (var (context, json, isSealed) in answers)
        {
            if (isSealed)
            {
                AssertNoContactPiiInJson(json, context);
                AssertIdentitySealedFlag(json, context);
            }

            if (!context.Contains("strategy read", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("strateg", json, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("guardrail", json, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("defaultsNotSaved", json, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                // T22f (3.5, question 9 (a)): the GET copy answer gains everyAcceptWaits, true with the setting's row missing.
                // T63d (T63-28): and the caller's own side's goal, fair-value not picked with no goal row.
                // T63f (T63-28): the reader's own side now has its platform default copy from the start;
                // the other side's copy is never in it (the secrets below).
                AssertOwnPlatformDefaultRead(json, negotiation, context);
            }

            foreach (var secret in secrets)
                Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    #endregion

    #region Health Endpoint - No Auth Required

    [Fact]
    public async Task Health_NoAuthRequired_NoContactPii()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/health");
        
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        AssertNoContactPiiInJson(json, "Health endpoint");
    }

    #endregion
}
