(function () {
  'use strict';
  if (window.__vhp_loaded) return;
  window.__vhp_loaded = true;

  var HOVER_DELAY = 200;
  var FRAME_INTERVAL = 120;
  var LOAD_TIMEOUT = 1500;
  var hoverTimer = null;
  var activeOverlay = null;
  var activeAbort = null;

  // === helpers ===
  function findCard(el) {
    var node = el;
    while (node && node !== document.body) {
      var cls = node.className || '';
      if (typeof cls === 'string' && (cls.indexOf('card') >= 0 || cls.indexOf('Card') >= 0 || cls.indexOf('item') >= 0 || cls.indexOf('Item') >= 0)) {
        return node;
      }
      node = node.parentElement;
    }
    return null;
  }

  function getItemId(card) {
    return card.getAttribute('data-id') || card.getAttribute('data-itemid') ||
           card.getAttribute('data-itemId') || card.getAttribute('data-serverid') || '';
  }

  function destroyOverlay() {
    if (activeOverlay) {
      if (activeOverlay._destroy) activeOverlay._destroy();
      activeOverlay.remove();
      activeOverlay = null;
    }
    if (activeAbort) { activeAbort.abort(); activeAbort = null; }
  }

  // === carousel ===
  function startCarousel(canvas, frameUrls, data, progressEl, tsEl) {
    var ctx = canvas.getContext('2d');
    var images = [];
    var currentIndex = 0;
    var timer = null;
    var segs = progressEl.querySelectorAll('.vhp-progress-segment');
    var totalDuration = data.duration || 0;
    var frameCount = data.frameCount || frameUrls.length;

    frameUrls.forEach(function (url, i) {
      var img = new Image();
      img.onload = function () {
        if (images.filter(function(x){return x&&x.complete;}).length === 1) {
          drawFrame(0);
          schedule();
        }
      };
      img.onerror = function () {};
      img.src = url;
      images[i] = img;
    });

    function drawFrame(index) {
      var img = images[index];
      if (!img || !img.complete) return;
      canvas.width = img.naturalWidth || canvas.width;
      canvas.height = img.naturalHeight || canvas.height;
      ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
      for (var s = 0; s < segs.length; s++) {
        segs[s].className = 'vhp-progress-segment' + (s === index ? ' active' : '');
      }
      if (totalDuration > 0) {
        var sec = (totalDuration / frameCount) * (index + 0.5);
        var m = Math.floor(sec / 60);
        var s = Math.floor(sec % 60);
        tsEl.textContent = m + ':' + (s < 10 ? '0' : '') + s;
      }
    }

    function schedule() {
      timer = setInterval(function () {
        currentIndex = (currentIndex + 1) % frameUrls.length;
        drawFrame(currentIndex);
      }, data.intervalMs || FRAME_INTERVAL);
    }

    activeOverlay._destroy = function () { clearInterval(timer); };
  }

  function createOverlay(card, data, frames) {
    destroyOverlay();
    var pos = window.getComputedStyle(card).position;
    if (pos === 'static') card.style.position = 'relative';

    var overlay = document.createElement('div');
    overlay.className = 'vhp-overlay';

    var canvas = document.createElement('canvas');
    canvas.width = data.frameWidth || 320;
    canvas.height = Math.round(canvas.width / 1.78);
    overlay.appendChild(canvas);

    var progress = document.createElement('div');
    progress.className = 'vhp-progress';
    for (var i = 0; i < frames.length; i++) {
      var seg = document.createElement('div');
      seg.className = 'vhp-progress-segment';
      progress.appendChild(seg);
    }
    overlay.appendChild(progress);

    var ts = document.createElement('div');
    ts.className = 'vhp-timestamp';
    overlay.appendChild(ts);

    card.appendChild(overlay);
    activeOverlay = overlay;
    startCarousel(canvas, frames, data, progress, ts);
  }

  function getApiToken() {
    try {
      // Try Emby's ApiClient
      if (window.ApiClient && window.ApiClient._serverInfo && window.ApiClient._serverInfo.AccessToken) {
        return window.ApiClient._serverInfo.AccessToken;
      }
      // Try Emby credentials
      if (window.credentials && window.credentials.token) {
        return window.credentials.token;
      }
    } catch(e) {}
    return '';
  }

  // === hover entry ===
  function onCardHover(card) {
    var itemId = getItemId(card);
    if (!itemId) return;
    var controller = new AbortController();
    activeAbort = controller;

    var timeout = new Promise(function (_, reject) {
      setTimeout(function () { reject(new Error('timeout')); }, LOAD_TIMEOUT);
    });
    var token = getApiToken();
    var headers = {};
    if (token) { headers['X-Emby-Token'] = token; }

    var fetchPromise = fetch('/Plugin/VideoHoverPreview/' + itemId + '/Frames', {
      signal: controller.signal,
      headers: headers
    }).then(function (r) { return r.ok ? r.json() : Promise.reject(); });

    Promise.race([fetchPromise, timeout])
      .then(function (data) {
        if (data && data.frames && data.frames.length > 0) {
          createOverlay(card, data, data.frames);
        }
      })
      .catch(function () { destroyOverlay(); });
  }

  function setupCard(card) {
    if (card.__vhp_setup) return;
    card.__vhp_setup = true;
    card.addEventListener('mouseenter', function () {
      hoverTimer = setTimeout(function () { onCardHover(card); }, HOVER_DELAY);
    });
    card.addEventListener('mouseleave', function () {
      clearTimeout(hoverTimer);
      destroyOverlay();
    });
  }

  function scanCards() {
    var all = document.querySelectorAll('.card, [class*="card"], [class*="Card"], [class*="item"], [class*="Item"]');
    for (var i = 0; i < all.length; i++) {
      if (getItemId(all[i])) setupCard(all[i]);
    }
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', function () {
      scanCards();
      new MutationObserver(scanCards).observe(document.body, { childList: true, subtree: true });
    });
  } else {
    scanCards();
    new MutationObserver(scanCards).observe(document.body, { childList: true, subtree: true });
  }
})();
