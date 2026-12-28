/**
 * S-F1 Reports (T24; A3, ADM-2, ADM-4; AdminReportsPage). Served only with a
 * valid session. The server writes every report as text, each open one with
 * its edit token and its buttons hidden, and one dialog for each action; the
 * words come in #reports-root's data-copy. Without this script the page only
 * reads. The filter and the pages are the audit list's (console-audit.js).
 *
 * Each button opens its dialog, and the dialog's own button sends one POST
 * under /admin/api/reports/{id}, with the report's edit token in If-Match and
 * the page's anti-forgery token in X-CSRF-TOKEN; it follows no redirect and
 * gives up after 15 seconds:
 *   Dismiss             -> /dismiss.
 *   Suspend participant -> /suspend, with the reason and the person shown.
 *   Remove listing      -> first /removal-intent, whose numbers the dialog
 *       shows; then /remove, with the reason, and the intent's token in
 *       X-Admin-Confirm-Token, never in an address. The token stays in this
 *       script's memory while the dialog is open, and goes with it.
 *
 * Replies:
 *   200 -> the page loads itself anew, puts the focus on its main area and
 *       says what was done in the shell's live region. What to say rides in
 *       the history entry's state, which only this script sets, never in the
 *       address.
 *   400 with fields.reason -> the server's sentence under the box, the focus
 *       on it; the text stays.
 *   400 otherwise -> "You can't do that. Nothing was changed.", and Reload:
 *       this page sends nothing that is answered so.
 *   409 at /remove -> nothing was removed: the numbers are asked for once
 *       more and shown, with a sentence that says so; the typed reason stays.
 *   409 otherwise -> the server's sentence, and Reload in place of the
 *       action: the report, or what it is about, is not as the page shows it.
 *   401 from the session gate -> sign-in with the "session ended" note.
 *   403 -> the gate did not take the page's token: a sentence, and Reload.
 *   Anything else, or no reply -> it may have gone through: a sentence that
 *       says so, and Reload.
 *
 * While a request is out the dialog's buttons are disabled and it does not
 * close, so a double click sends one request. Escape, Cancel and a press on
 * the backdrop close it otherwise; nothing is sent, and the focus goes back
 * to the button that opened it. Every dialog opens empty.
 *
 * T23e (A2): a listing's own page has the removal too, for that listing, on
 * hold or not (AdminReportsPage.RemovalOf): #reports-root is then in the
 * page's actions, data-api is /admin/api/artifacts and the edit token the
 * listing's own. Once removed, that page goes to its list (data-return),
 * which says so (console-delete.js), as after a delete. While the numbers are
 * asked for, the page's other actions are disabled. Its photos (T23) each have
 * a Remove photo: one dialog, no reason, POST /admin/api/photos/{id}/remove
 * with no edit token, 204; then the same page anew, with the next photo first.
 *
 * Nothing is stored. Text goes into the page through textContent only.
 */
(function () {
  "use strict";

  var TIMEOUT_MS = 15000;
  var SESSION_ENDED = "/admin/sign-in#ended";
  var GATE_DENIED = "Unauthorized";
  var TOKEN_HEADER = "X-Admin-Confirm-Token";
  var NOTE_KEY = "dwReportsNote";
  var NOTES = ["dismissed", "suspended", "removed", "photoRemoved"];

  var root = document.getElementById("reports-root");
  if (!root) return;
  // A helper did not arrive: the page stays as the server wrote it, read-only.
  if (typeof AdminRequest === "undefined" || typeof AdminDom === "undefined") return;

  var el = AdminDom.el;
  var text = AdminRequest.text;
  var api = root.getAttribute("data-api") || "";
  var copy = parse(root.getAttribute("data-copy")) || {};
  var live = el("console-status");
  var main = el("main");
  // A listing's own page: the list it goes to once the listing is removed; on this site, and nowhere else.
  var LIST = "/admin/artifacts";
  var returnTo = root.getAttribute("data-return");
  if (returnTo !== null && returnTo !== LIST && returnTo.indexOf(LIST + "?") !== 0) returnTo = LIST;

  function parse(raw) {
    try {
      var body = JSON.parse(raw);
      return body && typeof body === "object" && !Array.isArray(body) ? body : null;
    } catch (e) {
      return null;
    }
  }

  /* ---- What an action just did, said once the page has loaded anew ---- */

  var arrived = history.state && typeof history.state === "object" ? history.state[NOTE_KEY] : null;
  if (NOTES.indexOf(arrived) >= 0) {
    // Set by this script just before it loaded the page; used once, and gone from the history entry.
    history.replaceState(null, "", location.pathname + location.search);
    if (main) main.focus();
    // A moment after load, so that screen readers hear the change.
    setTimeout(function () { AdminDom.setText(live, copy[arrived]); }, 100);
  }

  function done(note) {
    var state = {};
    // Only a listing that is gone leaves its page.
    if (returnTo !== null && note === "removed") {
      state.dwDelete = note;
      history.replaceState(state, "", returnTo);
      location.reload();
      return;
    }
    state[NOTE_KEY] = note;
    history.replaceState(state, "", location.pathname + location.search);
    location.reload();
  }

  /* ---- Requests ---- */

  // The page is going away: an answer that arrives now changes nothing.
  var leaving = false;
  window.addEventListener("pagehide", function () { leaving = true; });
  window.addEventListener("pageshow", function () { leaving = false; });

  function csrfToken() {
    var meta = document.querySelector('meta[name="dw-csrf"]');
    return meta ? meta.getAttribute("content") || "" : "";
  }

  /** One POST about a report, or about a photo, which has its own address and no edit token. Resolves with { status, body }; with status 0 when there was no reply. */
  function send(report, action, payload, confirmToken) {
    var controller = new AbortController();
    var timer = setTimeout(function () { controller.abort(); }, TIMEOUT_MS);
    var headers = report.etag
      ? { "X-CSRF-TOKEN": csrfToken(), "If-Match": report.etag }
      : { "X-CSRF-TOKEN": csrfToken() };
    if (payload) headers["Content-Type"] = "application/json";
    if (confirmToken) headers[TOKEN_HEADER] = confirmToken;
    return fetch((report.api || api) + "/" + report.id + "/" + action, {
      method: "POST",
      headers: headers,
      body: payload ? JSON.stringify(payload) : undefined,
      credentials: "same-origin",
      redirect: "error",
      cache: "no-store",
      signal: controller.signal
    }).then(function (r) {
      return r.text().then(function (raw) {
        return { status: r.status, body: parse(raw) || {} };
      });
    }).catch(function () {
      return { status: 0, body: {} };
    }).then(function (reply) {
      clearTimeout(timer);
      return reply;
    });
  }

  /* ---- A dialog ---- */

  // A request is out: no dialog opens or closes meanwhile.
  var busy = false;
  var dialogs = [];

  function adrift(node) {
    var active = document.activeElement;
    return !active || active === document.body || active === document.documentElement || node.contains(active);
  }

  /** The dialog of one action, from its parts' ids: report-{key}-dialog, -confirm, -reason and the rest. */
  function dialogOf(key) {
    var node = el("report-" + key + "-dialog");
    if (!node || typeof node.showModal !== "function") return null;
    var part = function (name) { return el("report-" + key + "-" + name); };
    var d = {
      node: node,
      part: part,
      reason: part("reason"),
      act: part("confirm"),
      reload: part("reload"),
      cancel: part("cancel"),
      label: part("confirm").textContent,
      report: null,
      opener: null
    };
    dialogs.push(d);

    d.cancel.addEventListener("click", function () { if (!busy) node.close(); });
    d.reload.addEventListener("click", function () { location.reload(); });
    node.addEventListener("cancel", function (event) { if (busy) event.preventDefault(); });
    // A press on the backdrop: the dialog element itself, around its inner box.
    node.addEventListener("click", function (event) { if (event.target === node && !busy) node.close(); });
    // Tab and Shift+Tab go round the dialog's controls; the focus never leaves it for the page.
    node.addEventListener("keydown", function (event) {
      if (event.key !== "Tab") return;
      var usable = Array.prototype.filter.call(node.querySelectorAll("textarea, button"), function (c) {
        return !c.disabled && !c.hidden && !c.closest("[hidden]");
      });
      if (usable.length === 0) {
        event.preventDefault();
        return;
      }
      var first = usable[0];
      var last = usable[usable.length - 1];
      var at = document.activeElement;
      if (event.shiftKey && (at === first || !node.contains(at))) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && (at === last || !node.contains(at))) {
        event.preventDefault();
        first.focus();
      }
    });
    node.addEventListener("close", function () {
      if (node.open) return;
      var back = d.opener && document.contains(d.opener) ? d.opener : main;
      d.opener = null;
      d.report = null;
      d.token = null;
      if (d.reason) d.reason.value = "";
      if (back && adrift(node)) back.focus();
      // An engine may settle the focus after this event.
      setTimeout(function () {
        if (back && !node.open && adrift(node)) back.focus();
      }, 0);
    });
    return d;
  }

  // Escape is handled here, not left to the browser: WebKit fires no "cancel" for an Escape typed in
  // a dialog's box, and Chromium closes a modal dialog on a second Escape even when its "cancel" was
  // refused. It listens on the document, in the capture phase: while a request is out the buttons are
  // disabled, so the focus may have left the dialog for the body. An Escape meant for anything else is
  // left alone, and so is one that ends text composition.
  document.addEventListener("keydown", function (event) {
    if (event.isComposing || (event.key !== "Escape" && event.key !== "Esc")) return;
    for (var i = 0; i < dialogs.length; i += 1) {
      var node = dialogs[i].node;
      if (!node.open) continue;
      var target = event.target;
      if (target !== node && !node.contains(target) && target !== document.body && target !== document.documentElement) return;
      event.preventDefault();
      if (!busy) node.close();
      return;
    }
  }, true);

  /** Opens it for a report: named, empty, its action ready. */
  function open(d, report, opener, about) {
    d.report = report;
    d.opener = opener;
    AdminDom.setText(d.part("about"), about);
    AdminDom.setText(d.part("alert"), "");
    AdminDom.setText(d.act, d.label);
    AdminDom.show(d.act, true);
    AdminDom.show(d.reload, false);
    if (d.reason) {
      d.reason.value = "";
      AdminDom.setInvalid(d.reason, d.part("error"), "");
      AdminDom.show(d.part("field"), true);
    }
    if (!d.node.open) d.node.showModal();
    (d.reason || d.cancel).focus();
  }

  function setBusy(d, on, label) {
    busy = on;
    d.act.disabled = on;
    d.cancel.disabled = on;
    if (d.reason) d.reason.readOnly = on;
    if (on) d.node.setAttribute("aria-busy", "true");
    else d.node.removeAttribute("aria-busy");
    AdminDom.setText(d.act, on ? label : d.label);
  }

  /** The page is not as things are: the sentence, and Reload in place of the action. */
  function stop(d, sentence) {
    AdminDom.setText(d.part("alert"), sentence);
    AdminDom.show(d.act, false);
    AdminDom.show(d.reload, true);
    d.reload.focus();
  }

  /** Any answer but the one that was hoped for. */
  function refused(d, reply) {
    var body = reply.body;
    var sentence = body.fields && typeof body.fields === "object" ? text(body.fields.reason) : "";
    if (reply.status === 401 && body.error === GATE_DENIED) {
      location.replace(SESSION_ENDED);
    } else if (reply.status === 400 && sentence && d.reason) {
      AdminDom.setInvalid(d.reason, d.part("error"), sentence);
      d.reason.focus();
    } else if (reply.status === 400) {
      stop(d, copy.refused);
    } else if (reply.status === 409) {
      stop(d, text(body.message) || copy.changed);
    } else {
      stop(d, reply.status === 403 ? copy.pageTooOld : copy.unclear);
    }
  }

  /** Sends the dialog's action once; otherwise(reply) takes an answer that is neither a 200 nor a 204. */
  function run(d, action, payload, busyLabel, note, otherwise) {
    if (busy || !d.report) return;
    AdminDom.setText(d.part("alert"), "");
    if (d.reason) AdminDom.setInvalid(d.reason, d.part("error"), "");
    setBusy(d, true, busyLabel);
    send(d.report, action, payload, d.token).then(function (reply) {
      if (leaving) return;
      // Busy until the page goes: a second click sends nothing.
      if (reply.status === 200 || reply.status === 204) {
        done(note);
        return;
      }
      setBusy(d, false);
      (otherwise || refused)(d, reply);
    });
  }

  /* ---- The actions ---- */

  var dismiss = dialogOf("dismiss");
  if (dismiss) {
    dismiss.act.addEventListener("click", function () {
      run(dismiss, "dismiss", null, copy.dismissing, "dismissed");
    });
  }

  var suspend = dialogOf("suspend");
  if (suspend) {
    suspend.act.addEventListener("click", function () {
      if (!suspend.report) return;
      run(suspend, "suspend", { reason: suspend.reason.value, participantId: suspend.report.participant }, copy.suspending, "suspended");
    });
  }

  var photo = dialogOf("photo");
  if (photo) {
    photo.act.addEventListener("click", function () {
      run(photo, "remove", null, copy.removing, "photoRemoved");
    });
  }

  var remove = dialogOf("remove");

  /** The intent's numbers in the dialog, and its token kept; false when the answer is not one. */
  function showIntent(reply) {
    var body = reply.body;
    if (reply.status !== 200 || !text(body.confirmToken)) return false;
    remove.token = body.confirmToken;
    AdminDom.setText(remove.part("negotiations"), body.negotiationsEnded);
    AdminDom.setText(remove.part("offers"), body.offersCancelled);
    AdminDom.setText(remove.part("deals"), body.dealsKept);
    AdminDom.show(remove.part("numbers"), true);
    return true;
  }

  /** The removal was refused: what it would do is asked for again, and shown; the typed reason stays. */
  function askAgain(d, reply) {
    if (reply.status !== 409) {
      refused(d, reply);
      return;
    }
    d.token = null;
    setBusy(d, true, d.label);
    send(d.report, "removal-intent").then(function (again) {
      if (leaving) return;
      setBusy(d, false);
      if (!showIntent(again)) {
        refused(d, again);
        return;
      }
      AdminDom.setText(d.part("alert"), copy.review);
      d.act.focus();
    });
  }

  if (remove) {
    remove.act.addEventListener("click", function () {
      if (!remove.token) return;
      run(remove, "remove", { reason: remove.reason.value }, copy.removing, "removed", askAgain);
    });
  }

  /** On a listing's own page nothing else starts under the dialog while its numbers are asked for. */
  function lockPage(on) {
    var others = document.querySelectorAll("#edit-button, button.record-action, button.delete-open, button.photo-remove");
    Array.prototype.forEach.call(others, function (c) {
      if (on && !c.disabled) {
        c.disabled = true;
        c.setAttribute("data-removal-locked", "");
      } else if (!on && c.hasAttribute("data-removal-locked")) {
        c.disabled = false;
        c.removeAttribute("data-removal-locked");
      }
    });
  }

  function startRemoval(report, button) {
    if (busy) return;
    busy = true;
    button.disabled = true;
    lockPage(true);
    send(report, "removal-intent").then(function (reply) {
      if (leaving) return;
      busy = false;
      button.disabled = false;
      lockPage(false);
      open(remove, report, button, report.name);
      if (showIntent(reply)) return;
      // Nothing to remove, or not as the page shows it: no numbers, no reason to ask for.
      AdminDom.show(remove.part("numbers"), false);
      AdminDom.show(remove.part("field"), false);
      refused(remove, reply);
    });
  }

  /* ---- The reports ---- */

  /** Shows a report's button when its dialog is there, and wires it; without its dialog it goes. */
  function wire(button, d, start) {
    if (!button) return;
    if (!d) {
      button.parentNode.removeChild(button);
      return;
    }
    button.addEventListener("click", function () {
      if (!busy) start(button);
    });
  }

  Array.prototype.forEach.call(root.querySelectorAll(".report-record[data-etag], .report-listing[data-etag]"), function (record) {
    var suspendButton = record.querySelector(".report-suspend");
    var report = {
      id: record.getAttribute("data-id"),
      etag: record.getAttribute("data-etag"),
      name: record.getAttribute("data-name") || "",
      participant: suspendButton ? suspendButton.getAttribute("data-participant") : null
    };
    wire(record.querySelector(".report-dismiss"), dismiss, function (button) {
      open(dismiss, report, button, report.name);
    });
    wire(record.querySelector(".report-remove"), remove, function (button) {
      startRemoval(report, button);
    });
    wire(suspendButton, suspend, function (button) {
      open(suspend, report, button, button.getAttribute("data-person") + " (" + report.participant + ")");
      AdminDom.show(suspend.part("listing"), record.getAttribute("data-kind") === "listing");
    });
    var actions = record.querySelector(".report-actions");
    AdminDom.show(actions, !!actions.querySelector("button"));
  });

  /* ---- A listing's photos, on its own page ---- */

  Array.prototype.forEach.call(document.querySelectorAll(".photo-remove"), function (button) {
    var about = { id: button.getAttribute("data-id"), api: button.getAttribute("data-api"), name: button.getAttribute("data-name") || "" };
    wire(button, photo, function () {
      open(photo, about, button, about.name);
    });
    AdminDom.show(button, true);
  });
})();
