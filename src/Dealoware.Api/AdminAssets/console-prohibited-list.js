/**
 * S-E4 Prohibited list (T23e; A5; AdminProhibitedListPage). Served only with a valid session.
 * The server writes every row as text, its controls hidden, and three dialogs: the form of a
 * word, the form of a category, and the delete; the words come in #pl-root's data-copy.
 * Without this script the page only reads.
 *
 * Add a word and Add a category open their form empty and send one POST
 * /admin/api/prohibited-list. Edit opens the same form with the row's values and sends one
 * PATCH of that row with its edit token in If-Match. Delete asks the server first (POST
 * .../delete-intent), then the dialog asks; its Delete sends one DELETE with the intent's
 * token in X-Admin-Confirm-Token, never in an address. Every request carries the page's
 * anti-forgery token in X-CSRF-TOKEN, follows no redirect and gives up after 15 seconds.
 *   201, 200, 204 -> the page loads itself anew and says what was done in the shell's live
 *          region. What to say rides in the history entry's state, never in the address.
 *   400 with fields -> each sentence under its field (aria-invalid on it), the focus on the
 *          first; under the form, that nothing was saved, and a sentence for a member with no field.
 *   400 otherwise -> "You can't do that. Nothing was changed."
 *   404 -> the row was deleted meanwhile.
 *   409 -> the server's sentence (the row changed; the list is full; a category with words).
 *   401 from the session gate -> sign-in with the "session ended" note.
 *   Anything else, or no reply -> "That didn't go through." and nothing else.
 * Every text goes in through textContent or a field's value, never as markup.
 */
(function () {
  "use strict";

  var TIMEOUT_MS = 15000;
  var SESSION_ENDED = "/admin/sign-in#ended";
  var GATE_DENIED = "Unauthorized";
  var TOKEN_HEADER = "X-Admin-Confirm-Token";
  var NOTE_KEY = "dwProhibitedListNote";
  var NOTES = ["added", "saved", "deleted"];

  var root = document.getElementById("pl-root");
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
      if (body.error === "ConfirmTokenInvalid") return copy.tokenRefused;
      return AdminRequest.text(body.message) || copy.conflict;
    }
    return copy.retry;
  }

  function setBusy(on, buttons) {
    busy = on;
    buttons.forEach(function (b) { b.disabled = on; });
  }

  /* ---- Dialogs: each remembers what opened it and gives the focus back ---- */

  function dialogOf(id, onClosed) {
    var element = document.getElementById(id);
    if (!element) return null;
    var opener = null;
    var self = {
      element: element,
      open: function (from, first) {
        opener = from;
        if (typeof element.showModal === "function") element.showModal();
        else element.setAttribute("open", "");
        first.focus();
      },
      close: function () {
        if (busy) return;
        if (element.open) element.close();
        onClosed();
        if (opener && document.body.contains(opener)) opener.focus();
        else if (main) main.focus();
        opener = null;
      }
    };
    element.addEventListener("cancel", function (event) {
      event.preventDefault();
      self.close();
    });
    return self;
  }

  /* ---- The form of a word, and of a category ---- */

  function formOf(kind) {
    var id = "pl-" + kind;
    var form = document.getElementById(id + "-form");
    var target = null;
    var dialog = dialogOf(id + "-dialog", function () { target = null; });
    if (!form || !dialog) return null;
    var title = document.getElementById(id + "-title");
    var formError = document.getElementById(id + "-error");
    var save = form.querySelector(".pl-save");
    var cancel = form.querySelector(".pl-cancel");
    var fields = Array.prototype.slice.call(form.querySelectorAll("[data-key]"));
    var names = kind === "term" ? ["addTerm", "editTerm"] : ["addCategory", "editCategory"];

    function errorLineOf(field) {
      return document.getElementById(field.id + "-error");
    }

    function clearErrors() {
      fields.forEach(function (field) { AdminDom.setInvalid(field, errorLineOf(field), ""); });
      AdminDom.setText(formError, "");
    }

    /** Said inside the dialog (an alert): what is behind a modal dialog is not read out. */
    function fail(sentence) {
      AdminDom.setText(formError, sentence);
      save.focus();
    }

    /** The server's sentences under their fields; one for no field under the form. Focus on the first marked. */
    function showFaults(faults) {
      var first = null;
      var rest = [];
      Object.keys(faults).forEach(function (key) {
        var field = form.querySelector('[data-key="' + key + '"]');
        var sentence = AdminRequest.text(faults[key]);
        if (field) {
          AdminDom.setInvalid(field, errorLineOf(field), sentence);
          if (!first) first = field;
        } else {
          rest.push(sentence);
        }
      });
      AdminDom.setText(formError, [copy.notSaved].concat(rest).join(" "));
      if (first) first.focus();
    }

    /** The form's values as the API takes them: an empty choice is null. */
    function bodyOf() {
      var body = target.id ? {} : { kind: kind };
      fields.forEach(function (field) {
        var key = field.getAttribute("data-key");
        body[key] = key === "text" ? field.value : field.value || null;
      });
      return body;
    }

    cancel.addEventListener("click", dialog.close);
    form.addEventListener("submit", function (event) {
      event.preventDefault();
      if (busy || !target) return;
      clearErrors();
      var label = save.textContent;
      save.textContent = copy.saving;
      setBusy(true, [save, cancel]);
      var sent = target.id
        ? send("PATCH", api + "/" + target.id, bodyOf(), { "If-Match": target.etag })
        : send("POST", api, bodyOf(), {});
      sent.then(function (reply) {
        setBusy(false, [save, cancel]);
        save.textContent = label;
        if (signedOut(reply)) return;
        if (reply.status === 200 || reply.status === 201) {
          done(target.id ? "saved" : "added");
          return;
        }
        var body = reply.body || {};
        if (reply.status === 400 && body.fields && typeof body.fields === "object") showFaults(body.fields);
        else fail(sentenceOf(reply));
      }, function () {
        setBusy(false, [save, cancel]);
        save.textContent = label;
        fail(copy.retry);
      });
    });

    /** Opens the form: empty for an add, with the row's values for a change. */
    return function (opener, row) {
      if (busy) return;
      target = row || {};
      clearErrors();
      form.reset();
      AdminDom.setText(title, copy[names[row ? 1 : 0]]);
      if (row) fields.forEach(function (field) { field.value = row[field.getAttribute("data-key")]; });
      dialog.open(opener, fields[0]);
    };
  }

  /* ---- The delete ---- */

  function deleteOf() {
    var pending = null;
    var error = document.getElementById("pl-delete-error");
    var dialog = dialogOf("pl-delete-dialog", function () {
      pending = null;
      AdminDom.setText(error, "");
    });
    if (!dialog) return null;
    var name = document.getElementById("pl-delete-text");
    var confirmButton = document.getElementById("pl-delete-confirm");
    var cancelButton = document.getElementById("pl-delete-cancel");

    function fail(sentence) {
      AdminDom.setText(error, sentence);
      cancelButton.focus();
    }

    cancelButton.addEventListener("click", dialog.close);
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
        if (reply.status === 204) done("deleted");
        else fail(sentenceOf(reply));
      }, function () {
        setBusy(false, [confirmButton, cancelButton]);
        confirmButton.textContent = label;
        fail(copy.retry);
      });
    });

    return function (opener, row) {
      if (busy) return;
      setBusy(true, [opener]);
      send("POST", api + "/" + row.id + "/delete-intent", undefined, {}).then(function (reply) {
        setBusy(false, [opener]);
        if (signedOut(reply)) return;
        var body = reply.body || {};
        if (reply.status !== 200 || typeof body.confirmToken !== "string") {
          say(sentenceOf(reply));
          return;
        }
        pending = { id: row.id, token: body.confirmToken };
        // The word as the server has it now: the page may be older.
        AdminDom.setText(name, AdminRequest.text((body.identity || {}).text) || row.text);
        dialog.open(opener, cancelButton);
      }, function () {
        setBusy(false, [opener]);
        say(copy.retry);
      });
    };
  }

  /* ---- The controls ---- */

  var forms = { term: formOf("term"), category: formOf("category") };
  var askDelete = deleteOf();
  var add = document.getElementById("pl-add");
  if (add && forms.term && forms.category && askDelete) {
    add.hidden = false;
    ["term", "category"].forEach(function (kind) {
      var button = document.getElementById("pl-add-" + kind);
      button.addEventListener("click", function () { forms[kind](button, null); });
    });

    Array.prototype.forEach.call(root.querySelectorAll(".pl-entry"), function (entry) {
      // A category's own controls and name stand before its words', so the first found are its own.
      var actions = entry.querySelector(".pl-actions");
      var text = entry.querySelector(".pl-text");
      var kind = entry.getAttribute("data-kind");
      if (!actions || !text || !forms[kind]) return;
      var row = {
        id: entry.getAttribute("data-id"),
        etag: entry.getAttribute("data-etag"),
        text: text.textContent,
        categoryId: entry.getAttribute("data-category") || "",
        outcome: entry.getAttribute("data-outcome") || ""
      };
      actions.hidden = false;
      var edit = actions.querySelector(".pl-edit");
      edit.addEventListener("click", function () { forms[kind](edit, row); });
      var remove = actions.querySelector(".pl-delete");
      if (remove) remove.addEventListener("click", function () { askDelete(remove, row); });
    });
  }

  /* ---- Arrival: what the last change did ---- */

  var state = history.state;
  if (state && typeof state === "object" && NOTES.indexOf(state[NOTE_KEY]) >= 0) {
    var note = copy[state[NOTE_KEY]];
    history.replaceState(null, "", location.pathname + location.search + location.hash);
    // After the page has settled, so the region's change is heard.
    setTimeout(function () { say(note); }, 50);
  }
})();
