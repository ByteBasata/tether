/* Tether showcase — mobile navigation and screenshot lightbox. No dependencies. */
(function () {
  'use strict';

  var nav = document.getElementById('site-nav');
  var toggle = document.querySelector('.nav-toggle');
  if (nav && toggle) {
    var setNav = function (open) {
      toggle.setAttribute('aria-expanded', open ? 'true' : 'false');
      toggle.setAttribute('aria-label', open ? 'Close navigation' : 'Open navigation');
      nav.classList.toggle('is-open', open);
    };

    toggle.addEventListener('click', function () {
      setNav(toggle.getAttribute('aria-expanded') !== 'true');
    });

    var links = nav.querySelectorAll('a');
    for (var i = 0; i < links.length; i++) {
      links[i].addEventListener('click', function () { setNav(false); });
    }

    document.addEventListener('keydown', function (event) {
      if (event.key === 'Escape' && toggle.getAttribute('aria-expanded') === 'true') {
        setNav(false);
        toggle.focus();
      }
    });

    document.addEventListener('click', function (event) {
      if (toggle.getAttribute('aria-expanded') !== 'true') return;
      if (!nav.contains(event.target) && !toggle.contains(event.target)) setNav(false);
    });

    if (window.matchMedia) {
      var desktop = window.matchMedia('(min-width: 761px)');
      var onChange = function () { if (desktop.matches) setNav(false); };
      if (desktop.addEventListener) desktop.addEventListener('change', onChange);
      else if (desktop.addListener) desktop.addListener(onChange);
    }
  }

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
