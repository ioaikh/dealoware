/**
 * S-E3 Field checks (T61; A6, E1.8; AdminFieldChecksPage). Served only with a valid session.
 * The server writes every chain, entry and proposed word as text, each with its controls
 * hidden, and one delete dialog; the words come in #fc-root's data-copy. Without this script
 * the page only reads.
 *
 * Edit opens a chain's form; it sends one PUT /admin/api/field-checks/chains/{kind} with the
 * chain's edit token in If-Match: the steps that name a check, in order, and the end rule.
 * Add a word sends one POST .../terms. An entry's Delete asks in the modal dialog, whose
 * Delete sends one DELETE .../terms/{id}. Approve and Reject send one POST
 * .../proposals/{id}/approve or /reject with the word's edit token. Every request carries the
 * page's anti-forgery token in X-CSRF-TOKEN, follows no redirect and gives up after 15 seconds.
 *   200, 201, 204 -> the page loads itself anew and says what was done in the shell's live
 *          region. What to say rides in the history entry's state, which only this script
 *          sets, never in the address.
 *   400 with fields -> each sentence under its field (aria-invalid on it), the focus on the
 *          first; a sentence for a member with no field goes under the form.
 *   400 otherwise -> "You can't do that. Nothing was changed."
 *   404 -> it was deleted meanwhile.
 *   409 -> the server's sentence (it changed; the word is on a list; the lists are full).
 *   401 from the session gate -> sign-in with the "session ended" note.
 *   Anything else, or no reply -> "That didn't go through." and nothing else.
 * Every text goes in through textContent, never as markup.
 */
(function () {
  "use strict";

  var TIMEOUT_MS = 15000;
  var SESSION_ENDED = "/admin/sign-in#ended";
  var GATE_DENIED = "Unauthorized";
  var NOTE_KEY = "dwFieldChecksNote";
  var NOTES = ["saved", "added", "deleted", "approved", "rejected"];

  var root = document.getElementById("fc-root");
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

  function each(nodes, act) {
    Array.prototype.forEach.call(nodes, act);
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
  function send(method, path, payload, etag) {
    var controller = new AbortController();
    var timer = setTimeout(function () { controller.abort(); }, TIMEOUT_MS);
    var headers = { "X-CSRF-TOKEN": csrfToken() };
    if (payload !== undefined) headers["Content-Type"] = "application/json";
    if (etag) headers["If-Match"] = etag;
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
    if (reply.status === 409) return AdminRequest.text(body.message) || copy.conflict;
    return copy.retry;
  }

  function setBusy(on, buttons) {
    busy = on;
    buttons.forEach(function (b) { if (b) b.disabled = on; });
  }

  /* ---- Forms ---- */

  function formError(form) {
    return form.querySelector(".fc-form-error");
  }

  /** The error lines a form's fields name, by key: the steps of a chain share one. */
  function markField(form, key, sentence) {
    var field = key === "steps" ? form.querySelector('[data-step="adapter"]') : form.querySelector('[data-key="' + key + '"]');
    if (!field) return null;
    var line = key === "steps" ? document.getElementById(form.id.replace(/-form$/, "-steps-error")) : document.getElementById(field.id + "-error");
    AdminDom.setInvalid(field, line, sentence);
    return field;
  }

  function clearErrors(form) {
    if (form.querySelector("[data-step]")) markField(form, "steps", "");
    each(form.querySelectorAll("[data-key]"), function (field) { markField(form, field.getAttribute("data-key"), ""); });
    AdminDom.setText(formError(form), "");
  }

  /** The server's sentences under their fields; one for no field under the form. Focus on the first marked. */
  function showFaults(form, fields) {
    var first = null;
    var rest = [];
    Object.keys(fields).forEach(function (key) {
      var sentence = AdminRequest.text(fields[key]);
      var field = markField(form, key, sentence);
      if (field) first = first || field;
      else rest.push(sentence);
    });
    AdminDom.setText(formError(form), rest.join(" "));
    say(copy.notSaved);
    if (first) first.focus();
  }

  function submitForm(form, method, path, body, etag, note, busyText) {
    if (busy) return;
    clearErrors(form);
    var save = form.querySelector(".fc-save");
    var cancel = form.querySelector(".fc-cancel");
    var label = save.textContent;
    save.textContent = busyText;
    setBusy(true, [save, cancel]);
    send(method, path, body, etag).then(function (reply) {
      setBusy(false, [save, cancel]);
      save.textContent = label;
      if (signedOut(reply)) return;
      if (reply.status === 200 || reply.status === 201) {
        done(note);
        return;
      }
      var answer = reply.body || {};
      if (reply.status === 400 && answer.fields && typeof answer.fields === "object") {
        showFaults(form, answer.fields);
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
    opener.setAttribute("aria-expanded", "true");
    var first = form.querySelector("select, input");
    if (first) first.focus();
  }

  function closeForm(form, opener) {
    clearErrors(form);
    form.reset();
    form.hidden = true;
    opener.setAttribute("aria-expanded", "false");
    opener.focus();
  }

  /* ---- The chains ---- */

  each(root.querySelectorAll(".fc-chain"), function (chain) {
    var kind = chain.getAttribute("data-kind");
    var etag = chain.getAttribute("data-etag");
    var actions = chain.querySelector(".fc-actions");
    var form = chain.querySelector(".fc-form");
    if (!kind || !etag || !actions || !form) return;
    actions.hidden = false;
    var steps = form.querySelectorAll(".fc-step");

    /** What follows an answer is asked only of a step that names a check. */
    function matchMoves() {
      each(steps, function (step) {
        var named = step.querySelector('[data-step="adapter"]').value !== "";
        each(step.querySelectorAll('[data-step^="on"]'), function (move) { move.disabled = !named; });
      });
    }

    function bodyOf() {
      var body = { steps: [], endRule: form.querySelector('[data-key="endRule"]').value };
      each(steps, function (step) {
        var values = {};
        each(step.querySelectorAll("[data-step]"), function (field) { values[field.getAttribute("data-step")] = field.value; });
        if (values.adapter !== "") body.steps.push(values);
      });
      return body;
    }

    var edit = actions.querySelector(".fc-edit");
    edit.addEventListener("click", function () {
      if (form.hidden) {
        matchMoves();
        openForm(form, edit);
      } else {
        closeForm(form, edit);
      }
    });
    each(form.querySelectorAll('[data-step="adapter"]'), function (field) { field.addEventListener("change", matchMoves); });
    form.querySelector(".fc-cancel").addEventListener("click", function () { closeForm(form, edit); });
    form.addEventListener("submit", function (event) {
      event.preventDefault();
      submitForm(form, "PUT", api + "/chains/" + encodeURIComponent(kind), bodyOf(), etag, "saved", copy.saving);
    });
  });

  /* ---- Add a word ---- */

  var add = document.getElementById("fc-add");
  if (add) {
    var addOpen = document.getElementById("fc-add-open");
    var addForm = document.getElementById("fc-new-form");
    add.hidden = false;
    addOpen.addEventListener("click", function () {
      if (addForm.hidden) openForm(addForm, addOpen);
      else closeForm(addForm, addOpen);
    });
    addForm.querySelector(".fc-cancel").addEventListener("click", function () { closeForm(addForm, addOpen); });
    addForm.addEventListener("submit", function (event) {
      event.preventDefault();
      var body = {};
      each(addForm.querySelectorAll("[data-key]"), function (field) { body[field.getAttribute("data-key")] = field.value; });
      submitForm(addForm, "POST", api + "/terms", body, null, "added", copy.adding);
    });
  }

  /* ---- Delete an entry ---- */

  var dialog = document.getElementById("fc-delete-dialog");
  if (dialog) {
    var dialogWord = document.getElementById("fc-delete-word");
    var dialogError = document.getElementById("fc-delete-error");
    var confirmButton = document.getElementById("fc-delete-confirm");
    var cancelButton = document.getElementById("fc-delete-cancel");
    var pending = null;

    var closeDialog = function () {
      var opener = pending && pending.opener;
      pending = null;
      AdminDom.setText(dialogError, "");
      if (dialog.open) dialog.close();
      if (opener && document.body.contains(opener)) opener.focus();
      else if (main) main.focus();
    };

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
      send("DELETE", api + "/terms/" + pending.id).then(function (reply) {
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

    each(root.querySelectorAll(".fc-term"), function (row) {
      var id = row.getAttribute("data-id");
      var actions = row.querySelector(".row-actions");
      if (!id || !actions) return;
      actions.hidden = false;
      var remove = actions.querySelector(".fc-delete");
      remove.addEventListener("click", function () {
        if (busy) return;
        pending = { id: id, opener: remove };
        AdminDom.setText(dialogWord, row.querySelector(".fc-word").textContent);
        AdminDom.setText(dialogError, "");
        if (typeof dialog.showModal === "function") dialog.showModal();
        else dialog.setAttribute("open", "");
        cancelButton.focus();
      });
    });
  }

  /* ---- The queue ---- */

  each(root.querySelectorAll(".fc-proposal"), function (row) {
    var id = row.getAttribute("data-id");
    var etag = row.getAttribute("data-etag");
    var actions = row.querySelector(".row-actions");
    if (!id || !etag || !actions) return;
    actions.hidden = false;
    var approve = actions.querySelector(".fc-approve");
    var reject = actions.querySelector(".fc-reject");

    function decide(button, what, note) {
      button.addEventListener("click", function () {
        if (busy) return;
        setBusy(true, [approve, reject]);
        send("POST", api + "/proposals/" + id + "/" + what, undefined, etag).then(function (reply) {
          setBusy(false, [approve, reject]);
          if (signedOut(reply)) return;
          if (reply.status === 200) {
            done(note);
            return;
          }
          say(sentenceOf(reply));
        }, function () {
          setBusy(false, [approve, reject]);
          say(copy.retry);
        });
      });
    }

    decide(approve, "approve", "approved");
    decide(reject, "reject", "rejected");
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
