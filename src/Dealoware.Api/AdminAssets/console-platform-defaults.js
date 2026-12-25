/**
 * S-E2 Default strategies (T63c; A8, E5.9; AdminPlatformDefaultsPage). Served only with a
 * valid session. The server writes every row as text, each with its form and its controls
 * hidden, the Add section hidden, and one delete dialog; the words come in #pd-root's
 * data-copy. Without this script the page only reads.
 *
 * Add opens the create form; it sends one POST /admin/api/platform-defaults. Edit opens a
 * row's form; it sends one PATCH of that row with the row's edit token in If-Match.
 * "Use for its type" sends one PATCH {"inUse": true} with the token. Delete asks the server
 * first (POST .../delete-intent), then the modal dialog asks; its Delete sends one DELETE
 * with the intent's token in X-Admin-Confirm-Token, never in an address. Every request
 * carries the page's anti-forgery token in X-CSRF-TOKEN, follows no redirect and gives up
 * after 15 seconds.
 *   201, 200, 204 -> the page loads itself anew and says what was done in the shell's live
 *          region. What to say rides in the history entry's state, which only this script
 *          sets, never in the address.
 *   400 with fields -> each sentence under its field (aria-invalid on it), the focus on the
 *          first; a sentence for a member with no field goes under the form.
 *   400 otherwise -> "You can't do that. Nothing was changed."
 *   404 -> the row was deleted meanwhile.
 *   409 -> the server's sentence (the row changed; the most rows; the row in use).
 *   401 from the session gate -> sign-in with the "session ended" note.
 *   Anything else, or no reply -> "That didn't go through." and nothing else.
 * Every text goes in through textContent, never as markup.
 */
(function () {
  "use strict";

  var TIMEOUT_MS = 15000;
  var SESSION_ENDED = "/admin/sign-in#ended";
  var GATE_DENIED = "Unauthorized";
  var TOKEN_HEADER = "X-Admin-Confirm-Token";
  var NOTE_KEY = "dwPlatformDefaultsNote";
  var NOTES = ["saved", "added", "chosen", "deleted"];

  var root = document.getElementById("pd-root");
  if (!root) return;
  var api = root.getAttribute("data-api") || "";
  var copy = {};
  try {
    copy = JSON.parse(root.getAttribute("data-copy") || "{}") || {};
  } catch (e) {
    copy = {};
  }

  var live = document.getElementById("console-status");
  var main = document.getElementById("main");
  var busy = false;

  function say(message) {
    AdminDom.setText(live, message || "");
  }

  /* ---- Requests ---- */

  function csrfToken() {
    var meta = document.querySelector('meta[name="dw-csrf"]');
    return meta ? meta.getAttribute("content") || "" : "";
  }

  function parse(raw) {
    try {
      var body = JSON.parse(raw);
      return body && typeof body === "object" && !Array.isArray(body) ? body : null;
    } catch (e) {
      return null;
    }
  }

  /** One request to this page's API. Resolves with { status, body }; rejects when there was no reply. */
  function send(method, path, payload, extraHeaders) {
    var controller = new AbortController();
    var timer = setTimeout(function () { controller.abort(); }, TIMEOUT_MS);
    var headers = { "X-CSRF-TOKEN": csrfToken() };
    if (payload !== undefined) headers["Content-Type"] = "application/json";
    Object.keys(extraHeaders || {}).forEach(function (name) { headers[name] = extraHeaders[name]; });
    return fetch(path, {
      method: method,
      headers: headers,
      body: payload === undefined ? undefined : JSON.stringify(payload),
      credentials: "same-origin",
      redirect: "error",
      cache: "no-store",
      signal: controller.signal
    }).then(function (r) {
      return r.text().then(function (raw) {
        clearTimeout(timer);
        return { status: r.status, body: parse(raw) };
      });
    }, function (err) {
      clearTimeout(timer);
      throw err;
    });
  }

  function signedOut(reply) {
    var body = reply.body || {};
    if (reply.status === 401 && body.error === GATE_DENIED) {
      location.replace(SESSION_ENDED);
      return true;
    }
    return false;
  }

  /** Done: the page loads itself anew, then says so. */
  function done(note) {
    var state = {};
    state[NOTE_KEY] = note;
    history.replaceState(state, "", location.pathname + location.search);
    location.reload();
  }

  /** A sentence for a refusal that names no field. */
  function sentenceOf(reply) {
    var body = reply.body || {};
    if (reply.status === 400) return copy.refused;
    if (reply.status === 404) return copy.gone;
    if (reply.status === 409) {
      if (body.error === "Conflict") return AdminRequest.text(body.message) || copy.conflict;
      if (body.error === "ConfirmTokenInvalid") return copy.tokenRefused;
      return AdminRequest.text(body.error) || copy.conflict;
    }
    return copy.retry;
  }

  /* ---- Forms ---- */

  function fieldsOf(form) {
    return Array.prototype.slice.call(form.querySelectorAll("[data-key]"));
  }

  function errorLineOf(field) {
    return document.getElementById(field.id + "-error");
  }

  function formError(form) {
    return form.querySelector(":scope > p.field-error");
  }

  function clearErrors(form) {
    fieldsOf(form).forEach(function (field) { AdminDom.setInvalid(field, errorLineOf(field), ""); });
    AdminDom.setText(formError(form), "");
  }

  function textOrNull(value) {
    return value === "" ? null : value;
  }

  /** A whole number as a number; anything else as the text typed, which the server refuses with its sentence. */
  function numberOrText(value) {
    var trimmed = value.trim();
    if (trimmed === "") return null;
    return /^[0-9]{1,9}$/.test(trimmed) ? Number(trimmed) : trimmed;
  }

  /** The form's values as the API takes them. */
  function bodyOf(form) {
    var body = { guardrails: {} };
    fieldsOf(form).forEach(function (field) {
      var key = field.getAttribute("data-key");
      if (key === "type") body.type = field.value;
      else if (key === "name") body.name = textOrNull(field.value);
      else if (key === "strategyBody") body.strategyBody = textOrNull(field.value);
      else if (key === "maxRounds" || key === "endsAfterMinutes") body.guardrails[key] = numberOrText(field.value);
      else if (key === "acceptedTerms") {
        body.guardrails.acceptedTerms = field.value.split(/\r?\n/).map(function (line) { return line.trim(); })
          .filter(function (line) { return line !== ""; });
      } else if (key === "stricterAfterDeal") body.guardrails.stricterAfterDeal = field.checked;
    });
    return body;
  }

  /** The server's sentences under their fields; one for no field under the form. Focus on the first marked. */
  function showFaults(form, fields) {
    var first = null;
    var rest = [];
    Object.keys(fields).forEach(function (key) {
      var field = form.querySelector('[data-key="' + key + '"]');
      var sentence = AdminRequest.text(fields[key]);
      if (field) {
        AdminDom.setInvalid(field, errorLineOf(field), sentence);
        if (!first) first = field;
      } else {
        rest.push(sentence);
      }
    });
    AdminDom.setText(formError(form), rest.join(" "));
    say(copy.notSaved);
    if (first) first.focus();
  }

  function setBusy(on, buttons) {
    busy = on;
    buttons.forEach(function (b) { if (b) b.disabled = on; });
  }

  function submitForm(form, method, path, etag, note, busyText) {
    if (busy) return;
    clearErrors(form);
    var save = form.querySelector(".pd-save");
    var cancel = form.querySelector(".pd-cancel");
    var label = save.textContent;
    save.textContent = busyText;
    setBusy(true, [save, cancel]);
    var headers = etag ? { "If-Match": etag } : {};
    send(method, path, bodyOf(form), headers).then(function (reply) {
      setBusy(false, [save, cancel]);
      save.textContent = label;
      if (signedOut(reply)) return;
      if (reply.status === 200 || reply.status === 201) {
        done(note);
        return;
      }
      var body = reply.body || {};
      if (reply.status === 400 && body.fields && typeof body.fields === "object") {
        showFaults(form, body.fields);
        return;
      }
      var sentence = sentenceOf(reply);
      AdminDom.setText(formError(form), sentence);
      say(sentence);
    }, function () {
      setBusy(false, [save, cancel]);
      save.textContent = label;
      AdminDom.setText(formError(form), copy.retry);
      say(copy.retry);
    });
  }

  function openForm(form, opener) {
    form.hidden = false;
    if (opener) opener.setAttribute("aria-expanded", "true");
    var first = form.querySelector("[data-key]");
    if (first) first.focus();
  }

  function closeForm(form, opener) {
    clearErrors(form);
    form.reset();
    form.hidden = true;
    if (opener) {
      opener.setAttribute("aria-expanded", "false");
      opener.focus();
    }
  }

  /* ---- The create ---- */

  var create = document.getElementById("pd-create");
  if (create) {
    var createOpen = document.getElementById("pd-create-open");
    var createForm = document.getElementById("pd-new-form");
    create.hidden = false;
    createOpen.addEventListener("click", function () {
      if (createForm.hidden) openForm(createForm, createOpen);
      else closeForm(createForm, createOpen);
    });
    createForm.querySelector(".pd-cancel").addEventListener("click", function () { closeForm(createForm, createOpen); });
    createForm.addEventListener("submit", function (event) {
      event.preventDefault();
      submitForm(createForm, "POST", api, null, "added", copy.adding);
    });
  }

  /* ---- The rows ---- */

  var dialog = document.getElementById("pd-delete-dialog");
  var dialogName = document.getElementById("pd-delete-name");
  var dialogError = document.getElementById("pd-delete-error");
  var confirmButton = document.getElementById("pd-delete-confirm");
  var cancelButton = document.getElementById("pd-delete-cancel");
  var pending = null;

  function closeDialog() {
    if (!dialog) return;
    var opener = pending && pending.opener;
    pending = null;
    AdminDom.setText(dialogError, "");
    if (dialog.open) dialog.close();
    if (opener && document.body.contains(opener)) opener.focus();
    else if (main) main.focus();
  }

  if (dialog) {
    cancelButton.addEventListener("click", function () { if (!busy) closeDialog(); });
    dialog.addEventListener("cancel", function (event) {
      event.preventDefault();
      if (!busy) closeDialog();
    });
    confirmButton.addEventListener("click", function () {
      if (busy || !pending) return;
      var label = confirmButton.textContent;
      confirmButton.textContent = copy.deleting;
      setBusy(true, [confirmButton, cancelButton]);
      var headers = {};
      headers[TOKEN_HEADER] = pending.token;
      send("DELETE", api + "/" + pending.id, undefined, headers).then(function (reply) {
        setBusy(false, [confirmButton, cancelButton]);
        confirmButton.textContent = label;
        if (signedOut(reply)) return;
        if (reply.status === 204) {
          done("deleted");
          return;
        }
        AdminDom.setText(dialogError, sentenceOf(reply));
      }, function () {
        setBusy(false, [confirmButton, cancelButton]);
        confirmButton.textContent = label;
        AdminDom.setText(dialogError, copy.retry);
      });
    });
  }

  Array.prototype.forEach.call(root.querySelectorAll(".pd-record"), function (record) {
    var id = record.getAttribute("data-id");
    var etag = record.getAttribute("data-etag");
    var actions = record.querySelector(".pd-actions");
    var form = record.querySelector(".pd-form");
    if (!id || !etag || !actions || !form) return;
    actions.hidden = false;
    var path = api + "/" + id;

    var edit = actions.querySelector(".pd-edit");
    edit.addEventListener("click", function () {
      if (form.hidden) openForm(form, edit);
      else closeForm(form, edit);
    });
    form.querySelector(".pd-cancel").addEventListener("click", function () { closeForm(form, edit); });
    form.addEventListener("submit", function (event) {
      event.preventDefault();
      submitForm(form, "PATCH", path, etag, "saved", copy.saving);
    });

    var use = actions.querySelector(".pd-use");
    if (use) {
      use.addEventListener("click", function () {
        if (busy) return;
        setBusy(true, [use]);
        send("PATCH", path, { inUse: true }, { "If-Match": etag }).then(function (reply) {
          setBusy(false, [use]);
          if (signedOut(reply)) return;
          if (reply.status === 200) {
            done("chosen");
            return;
          }
          var body = reply.body || {};
          say(reply.status === 400 && body.fields ? AdminRequest.text(body.fields.inUse) || copy.refused : sentenceOf(reply));
        }, function () {
          setBusy(false, [use]);
          say(copy.retry);
        });
      });
    }

    var remove = actions.querySelector(".pd-delete");
    if (remove && dialog) {
      remove.addEventListener("click", function () {
        if (busy) return;
        setBusy(true, [remove]);
        send("POST", path + "/delete-intent", undefined, {}).then(function (reply) {
          setBusy(false, [remove]);
          if (signedOut(reply)) return;
          var body = reply.body || {};
          if (reply.status !== 200 || typeof body.confirmToken !== "string") {
            say(sentenceOf(reply));
            return;
          }
          pending = { id: id, token: body.confirmToken, opener: remove };
          var identity = body.identity || {};
          AdminDom.setText(dialogName, AdminRequest.text(identity.name) || id);
          AdminDom.setText(dialogError, "");
          if (typeof dialog.showModal === "function") dialog.showModal();
          else dialog.setAttribute("open", "");
          cancelButton.focus();
        }, function () {
          setBusy(false, [remove]);
          say(copy.retry);
        });
      });
    }
  });

  /* ---- Arrival: what the last change did ---- */

  var state = history.state;
  if (state && typeof state === "object" && NOTES.indexOf(state[NOTE_KEY]) >= 0) {
    var note = copy[state[NOTE_KEY]];
    history.replaceState(null, "", location.pathname + location.search + location.hash);
    // After the page has settled, so the region's change is heard.
    setTimeout(function () { say(note); }, 50);
  }
})();
