/**
 * The photos on a listing's own page (T23, A2; AdminListPages.PhotosSection).
 * Served only with a valid session. The server writes each photo's name, an
 * empty canvas and its sentence for a photo that does not come, both hidden.
 * This script asks the engine for each small picture (data-src, under
 * /admin/api/photos) and draws it. A canvas, because the console's pages may
 * load no image from any address: their content policy stays as it is.
 *
 * No reply within 15 seconds, any answer but a picture, or one the browser
 * cannot read: the sentence stands in the picture's place. Remove photo is
 * console-reports.js's, and works all the same. Nothing is stored.
 */
(function () {
  "use strict";

  var TIMEOUT_MS = 15000;

  Array.prototype.forEach.call(document.querySelectorAll(".photo[data-src]"), function (photo) {
    var canvas = photo.querySelector("canvas");
    var fault = photo.querySelector(".photo-fault");
    var controller = new AbortController();
    var timer = setTimeout(function () { controller.abort(); }, TIMEOUT_MS);
    canvas.hidden = false;
    fetch(photo.getAttribute("data-src"), {
      credentials: "same-origin",
      redirect: "error",
      cache: "no-store",
      signal: controller.signal
    }).then(function (reply) {
      if (reply.status !== 200) throw new Error("no picture");
      return reply.blob();
    }).then(function (file) {
      return createImageBitmap(file);
    }).then(function (picture) {
      canvas.width = picture.width;
      canvas.height = picture.height;
      canvas.getContext("2d").drawImage(picture, 0, 0);
      photo.setAttribute("data-drawn", "");
    }).catch(function () {
      canvas.hidden = true;
      fault.hidden = false;
    }).then(function () {
      clearTimeout(timer);
    });
  });
})();
