// Puts the icon sprite into the page once, so an icon (Shared/Icon.razor) is a reference within the document.
//
// Icons used to point at the sprite's address. The browser asks the server again for an icon drawn later, and never repeats a
// request that failed: an icon first shown while the engine was down stayed an empty square after it came back (UI test
// 2026-12-29, CN-21). Classic and external: the page's CSP allows no inline script.
(function () {
    'use strict';

    function add(text) {
        var sprite = new DOMParser().parseFromString(text, 'image/svg+xml').documentElement;
        if (sprite.nodeName !== 'svg') throw new Error('The icon sprite is not an SVG document.');
        sprite.setAttribute('aria-hidden', 'true');
        document.body.insertBefore(document.importNode(sprite, true), document.body.firstChild);
    }

    // The engine can go away while the page starts: ask until it answers.
    function load(wait) {
        fetch('lib/icons/akml-icons.svg')
            .then(function (reply) { if (!reply.ok) throw new Error('HTTP ' + reply.status); return reply.text(); })
            .then(add)
            .catch(function () { setTimeout(function () { load(Math.min(wait * 2, 15000)); }, wait); });
    }

    load(500);
})();
