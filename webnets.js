// What webchat.cs asks a network's own website: which chats its list shows, whether the right one is open,
// and where to write. Only looks at the page (and clicks a chat in its list); typing is done by webchat.cs.
// Nothing stays behind on the page. Called as (this)(net, what, arg, root) and answers with plain data.
(function (net, what, arg, root) {
  var path = location.pathname; if (root && path.indexOf(root) === 0) path = path.slice(root.length) || '/';
  var all = function (q, on) { return Array.prototype.slice.call((on || document).querySelectorAll(q)); };
  var one = function (q, on) { return (on || document).querySelector(q); };
  var clean = function (s) { return (s || '').replace(/[\uFEFF\u200B\u2060]/g, '').replace(/\s+/g, ' ').trim(); };
  var seen = function (e) { if (!e) return false; var r = e.getBoundingClientRect(); return r.width > 2 && r.height > 2; };
  // The text of a part of the page, emoji pictures included.
  var words = function (e) {
    if (!e) return ''; if (e.nodeType === 3) return e.nodeValue; if (e.nodeType !== 1) return '';
    if (e.tagName === 'IMG') return e.alt || ''; if (e.getAttribute('data-slate-placeholder') || e.getAttribute('aria-hidden') === 'true' && !one('img', e)) return '';
    if (e.tagName === 'BR') return '\n';
    return Array.prototype.map.call(e.childNodes, words).join('');
  };
  // The separate pieces of text in a row of a list, in the order they are read.
  var pieces = function (e) {
    var o = [], w = document.createTreeWalker(e, NodeFilter.SHOW_TEXT), n;
    while ((n = w.nextNode())) { var t = clean(n.nodeValue), p = n.parentElement; if (t && p && !p.closest('[aria-hidden=true]')) o.push({ t: t, b: +getComputedStyle(p).fontWeight >= 600, small: p.getBoundingClientRect().width <= 2 }); }
    return o;
  };
  var pic = function (e) { var i = all('img', e).filter(function (x) { return /^https:/.test(x.src) && x.width >= 16; })[0]; if (i) return i.src; i = one('image', e); return i ? i.getAttribute('xlink:href') || i.getAttribute('href') || '' : ''; };
  var roll = function (e) { while (e && e !== document.body) { var s = getComputedStyle(e).overflowY; if ((s === 'auto' || s === 'scroll') && e.scrollHeight > e.clientHeight + 4) return e; e = e.parentElement; } return null; };
  var DOT = /^[\s\u00B7\u2022\u2027.]*$/;
  var UNREAD = /^(unread|nepre\u010D\u00EDtan|neprecitan|non lu|ungelesen|no le\u00EDdo|nieprzeczytan|n\u00E3o lid|da leggere)/i;

  // A row of Instagram's or Messenger's list: the name, then the newest line, then how long ago.
  var row = function (e, id) {
    var p = pieces(e).filter(function (x) { return !DOT.test(x.t); }), big = p.filter(function (x) { return !x.small; });
    if (!big.length) return null;
    var last = big.slice(1).filter(function (x) { return !/^\d+\s*\S{1,4}\.?$/.test(x.t) && !UNREAD.test(x.t); }).map(function (x) { return x.t; }).join(' ').slice(0, 160);
    return { id: id, name: big[0].t.slice(0, 80), last: last, unread: p.some(function (x) { return UNREAD.test(x.t); }) || big[0].b && big.length > 1 && big[1].b ? 1 : 0, photo: pic(e), group: all('img', e).length > 1 };
  };

  var N = {
    Discord: {
      inside: function () { return /^\/channels\//.test(path) && !!one('nav, [class*=privateChannels], a[href*="/channels/@me"]'); },
      outside: function () { return /^\/(login|register)/.test(path); },
      rows: function () { return all('a[href*="/channels/@me/"]').filter(function (a) { return /\/channels\/@me\/\d+\/?$/.test(a.getAttribute('href')); }); },
      read: function (a) {
        var id = a.getAttribute('href').match(/(\d+)\/?$/)[1], said = clean(a.getAttribute('aria-label')), m = said.match(/^(?:unread, )?(.*) \(([^()]*)\)(?:, [^,]*)?$/i);
        var n = one('[class*=name] [class*=overflow], [class*=overflow]', a), name = clean(n && n.textContent) || (m ? m[1] : said) || (pieces(a)[0] || {}).t || '';
        return { id: id, name: name.slice(0, 80), last: '', unread: /^unread/i.test(said) || !!a.closest('[class*=unread]') ? 1 : 0, photo: pic(a).replace(/\.webp(\?|$)/, '.png$1').replace(/([?&])size=\d+/, '$1size=80'), group: !!m && /group|skupin/i.test(m[2]) };
      },
      url: function (id) { return '/channels/@me/' + id; },
      here: function (id) { return path.replace(/\/$/, '') === '/channels/@me/' + id; },
      field: function () { return all('[role=textbox][data-slate-editor=true], [role=textbox][contenteditable=true]').filter(seen).pop(); },
      bad: function () { var l = all('li[id^="chat-messages-"]').pop(); return !!l && !!one('[class*=isFailed]', l); },
      me: function () { return clean((one('[class*=panels] [class*=nameTag] [class*=title], [class*=panels] [class*=panelTitle]') || {}).textContent); }
    },
    Instagram: {
      inside: function () { return /^\/direct\//.test(path) && !one('input[type=password]'); },
      outside: function () { return /^\/accounts\/login/.test(path) || !!one('input[type=password]'); },
      check: function () { return /^\/(challenge|accounts\/(suspended|disabled)|auth_platform)/.test(path); },
      rows: function () {
        return all('[role=listitem], [role=list] [role=button], [role=navigation] [role=button], [aria-label][role=button][tabindex="0"]').filter(function (e) {
          return !one('[role=listitem]', e) && one('img, image', e) && pieces(e).length > 1 && e.getBoundingClientRect().height > 40 && !e.closest('[role=main] [role=grid], header'); })
          .filter(function (e, i, l) { return !l.some(function (o) { return o !== e && o.contains(e); }); });     // a row, not also the button in it
      },
      read: function (e) { var a = one('a[href*="/direct/t/"]', e) || e.closest('a[href*="/direct/t/"]'), r = row(e, ''); if (r) r.id = a ? a.getAttribute('href').match(/\/t\/(\d+)/)[1] : 'n:' + r.name; return r; },
      url: function (id) { return /^\d+$/.test(id) ? '/direct/t/' + id + '/' : ''; },
      here: function (id) {
        if (/^\d+$/.test(id)) return path.replace(/\/$/, '') === '/direct/t/' + id;
        if (!/^\/direct\/t\/\d+/.test(path)) return false;     // opened by its name: the name has to be on top of the chat
        var f = N.Instagram.field(), n = id.slice(2); if (!f) return false; var b = f.getBoundingClientRect();
        return all('h1, h2, header span, [role=button] span, a span').some(function (e) { var r = e.getBoundingClientRect(); return seen(e) && clean(e.textContent) === n && r.top < b.top - 100 && r.top < 160 && r.right > b.left && r.left < b.right; });
      },
      field: function () { return all('[role=textbox][contenteditable=true]').filter(seen).pop(); }
    },
    Messenger: {
      inside: function () { return /^\/messages/.test(path) && !one('input[type=password]'); },
      outside: function () { return /^\/login/.test(path) || !!one('input[name=pass]'); },
      check: function () { return /^\/(checkpoint|two_step_verification)/.test(path); },
      rows: function () { return all('a[href*="/t/"]').filter(function (a) { return /\/messages\/(e2ee\/)?t\/\d+/.test(a.getAttribute('href')) && pieces(a).length > 1; }); },
      read: function (a) { return row(a, a.getAttribute('href').match(/\/t\/(\d+)/)[1]); },
      url: function (id) { return '/messages/t/' + id + '/'; },
      here: function (id) { return new RegExp('^/messages/(e2ee/)?t/' + id + '/?$').test(path); },
      field: function () { return all('[role=textbox][contenteditable=true]').filter(seen).pop(); }
    },
    Slack: {
      inside: function () { return /^\/client\/[A-Z0-9]+/.test(path) && !!one('[data-qa=channel_sidebar], [data-qa^=channel_sidebar], [role=tree]'); },
      outside: function () { return /signin|get-started|workspace-signin/.test(path); },
      team: function () { return (path.match(/^\/client\/([A-Z0-9]+)/) || [])[1] || ''; },
      rows: function () { return all('[data-qa-channel-sidebar-channel-id]').filter(function (e) { return /^[CDG][A-Z0-9]{6,}$/.test(e.getAttribute('data-qa-channel-sidebar-channel-id')); }); },
      read: function (e) {
        var kind = e.getAttribute('data-qa-channel-sidebar-channel-type') || '', n = one('[data-qa^=channel_sidebar_name]', e) || e, name = clean(n.textContent), group = !/^im$/.test(kind) && !/^D/.test(e.getAttribute('data-qa-channel-sidebar-channel-id'));
        return { id: N.Slack.team() + '/' + e.getAttribute('data-qa-channel-sidebar-channel-id'), name: ((/channel|private/.test(kind) ? '#' : '') + name).slice(0, 80), last: '', unread: e.getAttribute('data-qa-channel-sidebar-channel-is-unread') === 'true' ? 1 : 0, photo: pic(e), group: group };
      },
      url: function (id) { return '/client/' + id; },
      here: function (id) { return path.replace(/\/$/, '') === '/client/' + id; },
      field: function () { return all('[data-qa=message_input] [role=textbox], [data-qa=message_input] .ql-editor').filter(seen)[0]; },
      button: function () { return all('[data-qa=texty_send_button]').filter(seen)[0]; }
    }
  };
  var x = N[net], f;
  if (!x) return null;
  switch (what) {
    case 'state': return { inside: x.inside(), outside: x.outside(), check: !!(x.check && x.check()), me: x.me ? x.me() : '' };
    case 'list': {
      var r = x.rows(), box = r.length ? roll(r[0].parentElement) : null, out = [], had = {};
      r.forEach(function (e) { var c = x.read(e); if (c && c.id && c.name && !(had[c.id + c.name] && !/^n:/.test(c.id))) { had[c.id + c.name] = 1; out.push(c); } });
      var end = !box || box.scrollTop + box.clientHeight >= box.scrollHeight - 4;
      if (box) { if (arg === 'top') box.scrollTop = 0; else if (arg === 'on') box.scrollTop += box.clientHeight * 0.8; }
      return { rows: out, end: end };
    }
    case 'open': {      // clicks it in the list, if the list shows it, and only if the name is there once
      var h = x.rows().filter(function (e) { var c = x.read(e); return c && c.id === arg; });
      if (h.length !== 1) return { many: h.length, url: x.url(arg) };
      (h[0].closest('a') || one('a[href]', h[0]) || (h[0].getAttribute('role') === 'button' ? h[0] : one('[role=button]', h[0])) || h[0]).click(); return { many: 1, url: x.url(arg) };
    }
    case 'url': return x.url(arg);
    case 'here': f = x.field(); return { here: x.here(arg), field: !!f, text: f ? clean(words(f)) : '' };
    case 'focus': f = x.field(); if (!f) return false; f.focus(); var s = getSelection(); if (s && !f.contains(s.anchorNode)) { var g = document.createRange(); g.selectNodeContents(f); g.collapse(false); s.removeAllRanges(); s.addRange(g); } return document.activeElement === f || f.contains(document.activeElement);
    case 'press': f = x.button && x.button(); if (!f) return false; if (f.disabled || f.getAttribute('aria-disabled') === 'true') return false; f.click(); return true;
    case 'bad': return !!(x.bad && x.bad());
    case 'look': return { path: path.replace(/[A-Z0-9]{7,}|\d{5,}/g, '#').slice(0, 60), rows: x.rows().length, field: !!x.field(), links: all('a').length, boxes: all('[role=textbox]').length };   // for the log: numbers only
  }
  return null;
})
