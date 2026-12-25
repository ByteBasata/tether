/* Tether showcase — screenshot lightbox. No dependencies. */
(function () {
  'use strict';

  var dialog = document.getElementById('lightbox');
  if (dialog && typeof dialog.showModal === 'function') {
    var dialogImg = dialog.querySelector('img');
    var dialogCap = dialog.querySelector('p');
    var shots = document.querySelectorAll('.shot img');

    var bindShot = function (img) {
      var open = function () {
        var figure = img.closest('figure');
        var caption = figure ? figure.querySelector('figcaption') : null;
        dialogImg.src = img.currentSrc || img.src;
        dialogImg.alt = img.alt;
        dialogCap.textContent = caption ? caption.textContent.trim() : img.alt;
        dialog.showModal();
      };

      img.setAttribute('tabindex', '0');
      img.setAttribute('role', 'button');
      img.addEventListener('click', open);
      img.addEventListener('keydown', function (event) {
        if (event.key === 'Enter' || event.key === ' ') {
          event.preventDefault();
          open();
        }
      });
    };

    for (var j = 0; j < shots.length; j++) bindShot(shots[j]);

    dialog.addEventListener('click', function (event) {
      if (event.target === dialog) dialog.close();
    });

    var close = dialog.querySelector('.lightbox-close');
    if (close) close.addEventListener('click', function () { dialog.close(); });
  }

  // Keep the footer year current
  var year = document.getElementById('year');
  if (year) year.textContent = String(new Date().getFullYear());
})();
