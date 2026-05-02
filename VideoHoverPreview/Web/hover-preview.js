(function () {
  'use strict';
  if (window.__vhp_loaded) return;
  window.__vhp_loaded = true;

  var HOVER_DELAY = 300;
  var hoverTimer = null;
  var currentCard = null;
  var videoCache = new WeakMap();

  function hideVideo(entry) {
    entry.video.pause();
    entry.video.style.display = 'none';
  }

  function showVideo(entry) {
    entry.video.style.display = '';
    entry.video.play();
  }

  function destroyVideo(entry) {
    entry.video.pause();
    entry.video.removeAttribute('src');
    entry.video.load();
    entry.video.remove();
    videoCache.delete(entry.card);
  }

  function getOrCreateVideo(card, itemId) {
    var entry = videoCache.get(card);
    if (entry) {
      if (entry.itemId === itemId) {
        showVideo(entry);
        return;
      }
      destroyVideo(entry);
    }

    var video = document.createElement('video');
    video.className = 'vhp-video';
    video.loop = true;
    video.muted = true;
    video.playsInline = true;
    video.src = '/web/vhp-frames/' + itemId + '/preview.mp4';

    // Popup above card, bottom edge at card's vertical center, horizontally centered
    var cr = card.getBoundingClientRect();
    var left = cr.left + (cr.width - 390) / 2;
    var top = cr.top + cr.height / 2 - 250;
    if (top < 10) top = 10;
    if (left < 10) left = 10;
    if (left + 390 > window.innerWidth - 10) left = window.innerWidth - 400;
    video.style.left = left + 'px';
    video.style.top = top + 'px';

    document.body.appendChild(video);

    video.oncanplay = function () { video.play(); };
    video.onerror = function () {
      videoCache.delete(card);
      video.remove();
    };

    videoCache.set(card, { card: card, video: video, itemId: itemId });
  }

  function onCardHover(card, itemId) {
    fetch('/web/vhp-frames/' + itemId + '/meta.json')
      .then(function (r) { return r.ok ? r.json() : Promise.reject(); })
      .then(function (meta) {
        if (meta) getOrCreateVideo(card, itemId);
      })
      .catch(function () {});
  }

  function getItemId(el) {
    var id = el.getAttribute('data-id') || el.getAttribute('data-itemid') ||
             el.getAttribute('data-itemId') || el.getAttribute('data-serverid');
    if (id) return id;
    var imgs = el.querySelectorAll('img');
    for (var i = 0; i < imgs.length; i++) {
      var s = imgs[i].src || imgs[i].getAttribute('data-src') || '';
      var m = s.match(/\/Items\/(\d+)\/Images\//);
      if (m) return m[1];
    }
    return '';
  }

  function init() {
    document.addEventListener('mouseover', function (e) {
      var el = e.target;
      var vw = window.innerWidth;
      while (el && el !== document.body) {
        var cls = (el.className || '').toString();
        var isCardLike = cls.indexOf('cardBox') >= 0 || cls.indexOf('card ') >= 0 ||
                         cls.indexOf('cardScalable') >= 0 || el.tagName === 'A';
        if (isCardLike) {
          var id = getItemId(el);
          var rect = el.getBoundingClientRect();
          if (id && rect.width < vw * 0.8) {
            if (currentCard === el) return;
            if (currentCard) {
              var prev = videoCache.get(currentCard);
              if (prev) hideVideo(prev);
            }
            currentCard = el;
            clearTimeout(hoverTimer);
            hoverTimer = setTimeout(function () { onCardHover(el, id); }, HOVER_DELAY);
            return;
          }
        }
        el = el.parentElement;
      }
    });

    document.addEventListener('mouseout', function (e) {
      if (!currentCard) return;
      var rel = e.relatedTarget;
      var entry = videoCache.get(currentCard);
      // Don't hide if moving into the popup video or back into the card
      if (rel && (currentCard === rel || currentCard.contains(rel) ||
          (entry && (entry.video === rel || entry.video.contains(rel))))) return;
      if (entry) hideVideo(entry);
      currentCard = null;
      if (hoverTimer) { clearTimeout(hoverTimer); hoverTimer = null; }
    });
  }

  init();
})();
