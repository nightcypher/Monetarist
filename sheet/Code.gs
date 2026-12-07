/** @OnlyCurrentDoc */
// Monetarist shared trip sheet and dashboard. One file: paste it into Extensions > Apps Script,
// then Deploy > New deployment > Web app (Execute as: Me, Who has access: Anyone). See SETUP.md.
// Nothing here needs editing. The first visit to the web app link creates the secret key.

const TABS = {
  Purchases: ['id', 'time', 'buyer', 'world', 'itemId', 'item', 'quality', 'qty', 'unitPrice', 'paid', 'method'],
  Sales: ['id', 'time', 'seller', 'itemId', 'item', 'quality', 'qty', 'net', 'method'],
  Items: ['key', 'item', 'want', 'bought', 'have', 'avgPaid', 'sell', 'profitEach', 'character', 'updated'],
  // Everything that happened, in time order, for charts: trips, list changes, purchases and sales.
  Activity: ['time', 'event', 'character', 'item', 'quality', 'qty', 'gil', 'detail'],
  // The seller's sell price each time it changes, for price trend charts.
  Prices: ['time', 'key', 'item', 'sell', 'profitEach', 'avgPaid'],
  Settings: ['setting', 'value'],
};

function doGet(e) {
  const p = e.parameter || {};
  const key = secretKey();
  if (!key) return welcomePage(createKey());

  const given = String(p.key || p.token || '');
  if (given !== key) {
    if (p.action) return json({ ok: false, error: 'wrong key: copy the Game link again' });
    return simplePage('Private Monetarist sheet', 'This link needs its key. Ask whoever set up the sheet for the full link.');
  }

  if (p.action === 'list') return json(list());
  if (p.view === 'dashboard') return dashboardPage(key);
  return welcomePage(key);
}

function doPost(e) {
  let p;
  try {
    p = JSON.parse(e.postData.contents);
  } catch (err) {
    return json({ ok: false, error: 'request was not JSON' });
  }
  if (!secretKey() || String(p.key || p.token || '') !== secretKey()) return json({ ok: false, error: 'wrong key: copy the Game link again' });

  const lock = LockService.getScriptLock();
  lock.waitLock(20000);
  try {
    const at = Number(p.at) || Date.now(), by = String(p.by || '');
    if (p.action === 'add') addPurchases(p.rows || []);
    else if (p.action === 'sales') addSales(p.rows || []);
    else if (p.action === 'status') {
      setItems(String(p.character || ''), p.items || []);
      recordPrices(p.items || []);
      if (p.world) setSetting('sellWorld', String(p.world));
    } else if (p.action === 'startTrip') {
      setSetting('tripStart', at);
      logActivity([[new Date(at), 'trip started', by, '', '', '', '', '']]);
    } else if (p.action === 'endTrip') {
      setSetting('tripEnd', at);
      logActivity([[new Date(at), 'trip ended', by, '', '', '', '', '']]);
    } else if (p.action === 'setList') {
      setSetting('listText', String(p.text || ''));
      setSetting('listUpdated', at);
      logActivity([[new Date(at), 'list changed', by, '', '', '', '', '']]);
    } else return json({ ok: false, error: 'unknown action ' + p.action });
  } finally {
    lock.releaseLock();
  }
  return json({ ok: true });
}

// Called by the dashboard page every minute.
function dashboardData(key) {
  if (key !== secretKey()) throw new Error('wrong key');
  return list();
}

// ---- data ----

function list() {
  const settings = {};
  rows('Settings').forEach(r => { settings[r.setting] = r.value; });

  const purchases = rows('Purchases').map(r => ({
    id: String(r.id),
    at: toMs(r.time),
    buyer: String(r.buyer),
    world: String(r.world),
    itemId: Number(r.itemId) || 0,
    item: String(r.item),
    quality: String(r.quality || 'NQ'),
    qty: Number(r.qty) || 0,
    unitPrice: Number(r.unitPrice) || 0,
    paid: Number(r.paid) || 0,
    method: String(r.method),
  })).filter(r => r.id && r.qty > 0);

  const sales = rows('Sales').map(r => ({
    id: String(r.id),
    at: toMs(r.time),
    seller: String(r.seller),
    itemId: Number(r.itemId) || 0,
    item: String(r.item),
    quality: String(r.quality || 'NQ'),
    qty: Number(r.qty) || 0,
    net: Number(r.net) || 0,
    method: String(r.method),
  })).filter(r => r.id && r.qty > 0);

  const items = rows('Items').map(r => ({
    key: String(r.key),
    item: String(r.item),
    want: Number(r.want) || 0,
    bought: Number(r.bought) || 0,
    have: Number(r.have) || 0,
    avgPaid: Number(r.avgPaid) || 0,
    sell: Number(r.sell) || 0,
    profitEach: Number(r.profitEach) || 0,
    character: String(r.character),
    updated: toMs(r.updated),
  }));

  return {
    ok: true,
    purchases: purchases,
    sales: sales,
    status: items,
    tripStart: Number(settings.tripStart) || 0,
    tripEnd: Number(settings.tripEnd) || 0,
    listText: String(settings.listText || ''),
    listUpdated: Number(settings.listUpdated) || 0,
    sellWorld: String(settings.sellWorld || ''),
  };
}

function addPurchases(incoming) {
  const sheet = tab('Purchases');
  const seen = new Set(rows('Purchases').map(r => String(r.id)));
  const out = [];
  incoming.forEach(r => {
    if (!r.id || seen.has(String(r.id))) return;
    seen.add(String(r.id));
    out.push([String(r.id), new Date(Number(r.at) || Date.now()), r.buyer || '', r.world || '', Number(r.itemId) || 0,
      r.item || '', r.quality || 'NQ', Number(r.qty) || 0, Number(r.unitPrice) || 0, Math.round(Number(r.paid) || 0), r.method || '']);
  });
  if (out.length) sheet.getRange(sheet.getLastRow() + 1, 1, out.length, out[0].length).setValues(out);
  logActivity(out.map(r => [r[1], 'bought', r[2], r[5], r[6], r[7], r[9] || Math.round(r[8] * r[7] * 1.05), r[3]]));
}

function addSales(incoming) {
  const sheet = tab('Sales');
  const seen = new Set(rows('Sales').map(r => String(r.id)));
  const out = [];
  incoming.forEach(r => {
    if (!r.id || seen.has(String(r.id))) return;
    seen.add(String(r.id));
    out.push([String(r.id), new Date(Number(r.at) || Date.now()), r.seller || '', Number(r.itemId) || 0,
      r.item || '', r.quality || 'NQ', Number(r.qty) || 0, Math.round(Number(r.net) || 0), r.method || '']);
  });
  if (out.length) sheet.getRange(sheet.getLastRow() + 1, 1, out.length, out[0].length).setValues(out);
  logActivity(out.map(r => [r[1], 'sold', r[2], r[4], r[5], r[6], r[7], 'after fees']));
}

// Rows can arrive late (a purchase uploads after a reconnect), so the tab is kept sorted by time.
function logActivity(entries) {
  if (!entries.length) return;
  const sheet = tab('Activity');
  sheet.getRange(sheet.getLastRow() + 1, 1, entries.length, TABS.Activity.length).setValues(entries);
  if (sheet.getLastRow() > 2) sheet.getRange(2, 1, sheet.getLastRow() - 1, TABS.Activity.length).sort(1);
}

// One row per item whenever its sell price changes, so price trends can be charted.
function recordPrices(items) {
  const last = {};
  rows('Prices').forEach(r => { last[r.key] = Number(r.sell) || 0; });
  const now = new Date();
  const out = items
    .filter(it => Math.round(Number(it.sell) || 0) > 0 && last[it.key] !== Math.round(Number(it.sell)))
    .map(it => [now, String(it.key), String(it.item || ''), Math.round(Number(it.sell)),
      Math.round(Number(it.profitEach) || 0), Math.round(Number(it.avgPaid) || 0)]);
  if (!out.length) return;
  const sheet = tab('Prices');
  sheet.getRange(sheet.getLastRow() + 1, 1, out.length, TABS.Prices.length).setValues(out);
}

// The seller's game reports every list item; rows no longer on the list are removed.
function setItems(character, items) {
  const sheet = tab('Items');
  const keep = sheet.getDataRange().getValues().slice(1).filter(r => r[8] !== character);
  const now = new Date();
  items.forEach(it => keep.push([String(it.key), String(it.item || ''), Number(it.want) || 0, Number(it.bought) || 0,
    Number(it.have) || 0, Math.round(Number(it.avgPaid) || 0), Math.round(Number(it.sell) || 0),
    Math.round(Number(it.profitEach) || 0), character, now]));
  const width = TABS.Items.length;
  if (sheet.getLastRow() > 1) sheet.getRange(2, 1, sheet.getLastRow() - 1, width).clearContent();
  if (keep.length) sheet.getRange(2, 1, keep.length, width).setValues(keep);
}

function setSetting(key, value) {
  const sheet = tab('Settings');
  const data = sheet.getDataRange().getValues();
  for (let i = 1; i < data.length; i++) {
    if (data[i][0] === key) {
      sheet.getRange(i + 1, 2).setValue(value);
      return;
    }
  }
  sheet.appendRow([key, value]);
}

function tab(name) {
  const book = SpreadsheetApp.getActiveSpreadsheet();
  let sheet = book.getSheetByName(name);
  if (!sheet) {
    sheet = book.insertSheet(name);
    sheet.appendRow(TABS[name]);
    sheet.setFrozenRows(1);
    sheet.getRange(1, 1, 1, TABS[name].length).setFontWeight('bold');
  }
  return sheet;
}

function rows(name) {
  const data = tab(name).getDataRange().getValues();
  const head = data.shift() || [];
  return data.filter(r => r.some(v => v !== '')).map(r => {
    const o = {};
    head.forEach((h, i) => { o[h] = r[i]; });
    return o;
  });
}

function toMs(v) {
  return v instanceof Date ? v.getTime() : Number(v) || 0;
}

// ---- key ----

function secretKey() {
  return PropertiesService.getScriptProperties().getProperty('KEY') || '';
}

function createKey() {
  const key = Utilities.getUuid().replace(/-/g, '').slice(0, 24);
  PropertiesService.getScriptProperties().setProperty('KEY', key);
  Object.keys(TABS).forEach(tab);
  return key;
}

// ---- pages ----

function json(obj) {
  return ContentService.createTextOutput(JSON.stringify(obj)).setMimeType(ContentService.MimeType.JSON);
}

function page(title, body) {
  return HtmlService.createHtmlOutput(
    '<!doctype html><html><head><meta charset="utf-8"><title>' + title + '</title>' +
    '<link href="https://fonts.googleapis.com/css2?family=Fredoka:wght@500;600;700&family=Nunito:wght@500;600;700;800&display=swap" rel="stylesheet">' +
    '<style>' + STYLE + '</style></head><body>' + body + '</body></html>')
    .setTitle(title)
    .addMetaTag('viewport', 'width=device-width, initial-scale=1');
}

function simplePage(title, text) {
  return page(title, '<main class="wrap"><section class="hero card"><div><div class="kick">✧ monetarist ✧</div><h1>' + title + '</h1><p>' + text + '</p></div></section></main>');
}

function welcomePage(key) {
  const base = ScriptApp.getService().getUrl();
  const game = base + '?key=' + key;
  const dash = base + '?view=dashboard&key=' + key;
  return page('Monetarist links',
    '<main class="wrap">' +
    '<section class="hero card"><div><div class="kick">✧ monetarist ✧</div><h1>Your sheet is <span class="pk">ready</span></h1>' +
    '<p>Keep these two links private. Anyone with them can see and change your trip.</p></div>' + MASCOT + '</section>' +
    '<section class="card step"><h2>1. Game link</h2><p>In each game type <b>/monetarist config</b>, open <b>Role and sharing</b>, and paste this into <b>Sheet link</b>.</p>' +
    '<div class="copy"><input id="g" readonly value="' + game + '"><button class="btn small" onclick="cp(\'g\',this)">Copy</button></div></section>' +
    '<section class="card step"><h2>2. Dashboard</h2><p>Open this in your browser and bookmark it. It shows the trip live.</p>' +
    '<div class="copy"><input id="d" readonly value="' + dash + '"><button class="btn small" onclick="cp(\'d\',this)">Copy</button></div>' +
    '<p><a class="btn ghost small" href="' + dash + '" target="_blank">Open dashboard</a></p></section>' +
    '</main><script>function cp(id,b){var i=document.getElementById(id);i.select();' +
    'try{navigator.clipboard.writeText(i.value).then(function(){b.textContent="Copied ✓"},function(){document.execCommand("copy");b.textContent="Copied ✓"})}' +
    'catch(e){document.execCommand("copy");b.textContent="Copied ✓"}}</script>');
}

function dashboardPage(key) {
  const boot = JSON.stringify(list()).replace(/</g, '\\u003c');
  // Function replacers, so a "$" in an item name can't be read as a replacement pattern.
  return page('Monetarist trip board', DASHBOARD
    .replace('__KEY__', () => JSON.stringify(key))
    .replace('__DATA__', () => boot)
    .replace('__MASCOT__', () => MASCOT));
}

const MASCOT =
  '<svg class="mascot" viewBox="0 0 220 190" aria-hidden="true"><defs>' +
  '<linearGradient id="mc" x1="0" y1="0" x2="1" y2="1"><stop offset="0" style="stop-color:var(--m1)"/><stop offset=".55" style="stop-color:var(--m2)"/><stop offset="1" style="stop-color:var(--m3)"/></linearGradient>' +
  '<linearGradient id="gc" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#ffeaa8"/><stop offset="1" stop-color="#e0a133"/></linearGradient>' +
  '<symbol id="sp" viewBox="-10 -10 20 20"><path d="M0-10C1-2 2-1 10 0 2 1 1 2 0 10-1 2-2 1-10 0-2-1-1-2 0-10Z"/></symbol>' +
  '<symbol id="coin" viewBox="-20 -9 40 18"><ellipse cy="3" rx="19" ry="6" fill="#c4861f"/><ellipse rx="19" ry="6" fill="url(#gc)"/><ellipse rx="11" ry="3.4" fill="none" stroke="#fff4cc" stroke-width="1.5"/></symbol></defs>' +
  '<ellipse cx="112" cy="176" rx="52" ry="8" fill="#b48ad8" opacity=".25"/><g class="bob">' +
  '<path d="M112 12 160 82 112 166 64 82Z" fill="url(#mc)" stroke="#fff" stroke-width="4" stroke-linejoin="round"/>' +
  '<path d="M112 12 160 82 112 92Z" fill="#fff" opacity=".45"/>' +
  '<ellipse cx="96" cy="94" rx="5.5" ry="7" fill="#4b3557"/><ellipse cx="128" cy="94" rx="5.5" ry="7" fill="#4b3557"/>' +
  '<circle cx="98" cy="91" r="2" fill="#fff"/><circle cx="130" cy="91" r="2" fill="#fff"/>' +
  '<path d="M104 106q4 5 8 0q4 5 8 0" fill="none" stroke="#4b3557" stroke-width="3" stroke-linecap="round"/>' +
  '<ellipse cx="84" cy="108" rx="9" ry="5" fill="#ff8fbf" opacity=".7"/><ellipse cx="140" cy="108" rx="9" ry="5" fill="#ff8fbf" opacity=".7"/></g>' +
  '<g fill="#ffc6e0" class="tw"><use href="#sp" x="24" y="30" width="20" height="20"/><use href="#sp" x="176" y="44" width="16" height="16"/></g>' +
  '<g fill="#fff3b0" class="tw2"><use href="#sp" x="170" y="6" width="22" height="22"/><use href="#sp" x="38" y="104" width="14" height="14"/></g>' +
  '<use href="#coin" x="150" y="150" width="40" height="18"/><use href="#coin" x="150" y="141" width="40" height="18"/><use href="#coin" x="176" y="154" width="40" height="18"/></svg>';

// Strawberry-milk palette and components borrowed from the flip-tracker scanner, so the two look like one family.
const STYLE = [
  ':root{color-scheme:light dark;',
  '--bg:light-dark(#fff3f8,#211a2c);--dot:light-dark(#ffdcea,#2c2340);--panel:light-dark(#ffffff,#2b2240);--soft:light-dark(#fff7fb,#251d37);',
  '--line:light-dark(#ffd3e4,#463862);--ink:light-dark(#4b3557,#fbeefa);--mute:light-dark(#9a7ea8,#c3aad3);',
  '--pink:light-dark(#ff6fae,#ff93c6);--gold:light-dark(#d8901f,#ffd06e);--jp:light-dark(#f2557f,#ff92b1);--na:light-dark(#4f9cf2,#8ec5ff);',
  '--good:light-dark(#1fa673,#7fe6b8);--bad:light-dark(#e2476b,#ff8ea6);--shadow:light-dark(#ff9cc533,#00000066);',
  '--h1:light-dark(#ffe1ef,#3a2752);--h2:light-dark(#efe4ff,#2a2a55);--h3:light-dark(#dff3ff,#1f3050);--m1:#e9f8ff;--m2:#9fd8ff;--m3:#8aa6ff;--onacc:light-dark(#fff,#24172f)}',
  '*{box-sizing:border-box;min-width:0}',
  'body{margin:0;color:var(--ink);font:16px/1.55 Nunito,system-ui,sans-serif;overflow-x:clip;background:var(--bg) radial-gradient(var(--dot) 2px,transparent 2.5px) 0 0/26px 26px}',
  'h1,h2,h3{font-family:Fredoka,Nunito,system-ui,sans-serif;font-weight:600;line-height:1.1;margin:0;text-wrap:balance}',
  '.wrap{max-width:1180px;margin:0 auto;padding:18px max(4vw,16px) 40px;display:grid;grid-template-columns:minmax(0,1fr);gap:18px}',
  '.card{background:var(--panel);border:2px solid var(--line);border-radius:24px;box-shadow:0 10px 28px -14px var(--shadow)}',
  '.hero{display:grid;grid-template-columns:minmax(0,1fr) 200px;align-items:center;gap:10px 20px;padding:22px 26px;background:linear-gradient(120deg,var(--h1),var(--h2) 60%,var(--h3))}',
  '.hero h1{font-size:clamp(28px,4.2vw,44px)}.pk{color:var(--pink)}',
  '.kick{font-family:Fredoka,Nunito,sans-serif;font-weight:600;color:var(--pink);font-size:15px;margin-bottom:6px}',
  '.hero p{margin:8px 0 0;color:var(--mute);font-weight:600;max-width:60ch}',
  '.mascot{width:100%;height:170px}.bob{animation:bob 3.2s ease-in-out infinite}@keyframes bob{50%{transform:translateY(-6px)}}',
  '@media(max-width:640px){.hero{grid-template-columns:1fr}.mascot{display:none}}',
  '.step{padding:18px 20px;display:grid;gap:10px}.step h2{font-size:20px;color:var(--pink)}.step p{margin:0;font-weight:600}',
  '.copy{display:flex;gap:8px;flex-wrap:wrap}.copy input{flex:1 1 280px;height:42px;padding:0 14px;border:2px solid var(--line);border-radius:999px;background:var(--soft);color:var(--ink);font:600 13px Nunito,sans-serif}',
  '.btn{display:inline-flex;align-items:center;justify-content:center;height:42px;padding:0 20px;border-radius:999px;border:0;background:linear-gradient(180deg,color-mix(in srgb,var(--pink) 72%,#fff),var(--pink));color:var(--onacc);font:600 16px Fredoka,Nunito,sans-serif;cursor:pointer;text-decoration:none;box-shadow:0 3px 0 color-mix(in srgb,var(--pink) 72%,#000)}',
  '.btn:active{transform:translateY(3px);box-shadow:none}.btn.small{height:38px;font-size:15px}',
  '.btn.ghost{background:var(--panel);color:var(--mute);border:2px solid var(--line);box-shadow:0 3px 0 var(--line)}',
  '.btn:focus-visible,input:focus-visible{outline:3px solid var(--pink);outline-offset:2px}',
  '.kpis{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(190px,100%),1fr));gap:14px}',
  '.kpi{background:var(--panel);border:2px solid var(--line);border-radius:22px;padding:14px 16px 14px 60px;position:relative;box-shadow:0 10px 24px -16px var(--shadow)}',
  '.kpi::before{content:"";position:absolute;left:14px;top:50%;width:34px;height:34px;margin-top:-17px;border-radius:50%;background:radial-gradient(circle at 35% 30%,#fff,color-mix(in srgb,var(--pink) 50%,#fff) 55%,var(--pink))}',
  '.kpi:nth-child(2)::before{background:radial-gradient(circle at 35% 30%,#fff8d6,#ffd36e 55%,#d8901f)}',
  '.kpi:nth-child(3)::before{background:radial-gradient(circle at 35% 30%,#fff,color-mix(in srgb,var(--good) 45%,#fff) 55%,var(--good))}',
  '.kpi:nth-child(4)::before{background:radial-gradient(circle at 35% 30%,#fff,color-mix(in srgb,var(--na) 45%,#fff) 55%,var(--na))}',
  '.kpi:nth-child(5)::before{background:radial-gradient(circle at 35% 30%,#fff8d6,#ffd36e 55%,#d8901f)}',
  '.chart{padding:10px 14px 14px}.chart svg{width:100%;height:auto;display:block}.chart text{fill:var(--mute);font:700 11px Nunito,sans-serif}',
  '.legend{display:flex;gap:14px;flex-wrap:wrap;font-size:13px;font-weight:700;color:var(--mute);padding:0 4px 6px}.legend i{display:inline-block;width:12px;height:12px;border-radius:4px;margin-right:6px;vertical-align:-1px}',
  '.kpi b{display:block;font:600 clamp(22px,3vw,30px) Fredoka,Nunito,sans-serif;font-variant-numeric:tabular-nums;white-space:nowrap}',
  '.kpi span{font-size:13px;color:var(--mute);font-weight:700}',
  '.meter{height:16px;background:var(--soft);border:2px solid var(--line);border-radius:99px;overflow:hidden}',
  '.meter i{display:block;height:100%;border-radius:99px;background:repeating-linear-gradient(-45deg,#ffffff55 0 8px,transparent 8px 16px),linear-gradient(90deg,var(--jp),var(--gold),var(--na));transition:width .4s}',
  '.prog{padding:14px 18px;display:grid;gap:8px}.prog div.lbl{display:flex;justify-content:space-between;flex-wrap:wrap;gap:6px;font-weight:700;color:var(--mute);font-size:14px}',
  '.box{overflow:hidden}.boxhead{display:flex;flex-wrap:wrap;gap:8px 14px;align-items:center;padding:12px 16px;border-bottom:2px solid var(--line);background:var(--soft)}',
  '.boxhead h2{font-size:20px;color:var(--pink)}.boxhead small{font-size:13px;font-weight:700;color:var(--mute)}',
  '.scroll{overflow-x:auto}table{width:100%;border-collapse:collapse;font-size:15px}',
  'th,td{padding:9px 10px;border-bottom:1px solid var(--line);text-align:right;white-space:nowrap}',
  'th{font-size:13px;color:var(--mute);font-weight:800}th:first-child,td:first-child{text-align:left;white-space:normal;min-width:190px;padding-left:16px}',
  'td{font-variant-numeric:tabular-nums}tr:last-child td{border-bottom:0}',
  '.q{display:inline-block;font:600 11px Fredoka,Nunito,sans-serif;padding:1px 8px;border-radius:99px;margin-left:6px;background:color-mix(in srgb,var(--pink) 12%,var(--panel));color:var(--mute)}',
  '.q.hq{background:linear-gradient(180deg,#fff1c2,#ffd36e);color:#6b4500}',
  '.pill{display:inline-block;font:600 12px Fredoka,Nunito,sans-serif;padding:2px 10px;border-radius:99px;border:2px solid var(--line);color:var(--mute)}',
  '.pill.good{color:var(--good);border-color:color-mix(in srgb,var(--good) 45%,var(--line))}.pill.bad{color:var(--bad);border-color:color-mix(in srgb,var(--bad) 45%,var(--line))}',
  '.pill.gold{color:var(--gold);border-color:color-mix(in srgb,var(--gold) 45%,var(--line))}',
  '.pos{color:var(--good);font-weight:700}.neg{color:var(--bad);font-weight:700}.mute{color:var(--mute)}',
  '.empty{padding:22px 16px;margin:0;color:var(--mute);font-weight:600}',
  '.foot{display:flex;flex-wrap:wrap;gap:10px;align-items:center;justify-content:space-between;color:var(--mute);font-weight:700;font-size:13px}',
  '@media (prefers-reduced-motion:reduce){*{animation:none!important;transition:none!important}}',
].join('');

const DASHBOARD = [
  '<main class="wrap">',
  '<section class="hero card"><div><div class="kick">✧ monetarist trip board ✧</div>',
  '<h1>Gil <span class="pk">run</span> in progress</h1><p id="sub">Loading the trip…</p></div>__MASCOT__</section>',
  '<section class="kpis">',
  '<div class="kpi"><b id="kSpent">0</b><span>gil spent this trip</span></div>',
  '<div class="kpi"><b id="kProfit">–</b><span>expected profit at today\'s prices</span></div>',
  '<div class="kpi"><b id="kBought">0</b><span>units bought</span></div>',
  '<div class="kpi"><b id="kRecv">0</b><span>units with the seller or sold</span></div>',
  '<div class="kpi"><b id="kEarned">0</b><span id="kEarnedNote">gil earned from sales</span></div>',
  '</section>',
  '<section class="card box"><div class="boxhead"><h2>✧ Spent vs earned</h2><small>this trip, over time</small></div>',
  '<div class="chart" id="chart"></div><p class="empty" id="cEmpty" hidden>The chart fills in as purchases and sales come in.</p></section>',
  '<section class="card prog"><div class="lbl"><span id="pLabel">Shopping list</span><span id="pPct"></span></div><div class="meter"><i id="pBar" style="width:0"></i></div></section>',
  '<section class="card box"><div class="boxhead"><h2>♡ Shopping list</h2><small id="iNote"></small></div>',
  '<div class="scroll"><table><thead><tr><th>Item</th><th>Wanted</th><th>Bought</th><th>With seller</th><th>Sold</th><th>Avg paid</th><th>Sells for</th><th>Profit each</th><th>Expected</th><th></th></tr></thead>',
  '<tbody id="items"></tbody></table></div><p class="empty" id="iEmpty" hidden>Nothing yet. Once the seller\'s game is connected, the shopping list shows up here.</p></section>',
  '<section class="card box"><div class="boxhead"><h2>✧ Purchases</h2><small>newest first</small></div>',
  '<div class="scroll"><table><thead><tr><th>Item</th><th>When</th><th>Qty</th><th>Paid</th><th>Each</th><th>World</th><th>Buyer</th></tr></thead>',
  '<tbody id="buys"></tbody></table></div><p class="empty" id="bEmpty" hidden>No purchases this trip yet. They appear here a few seconds after the buyer buys.</p></section>',
  '<section class="card box"><div class="boxhead"><h2>♡ Sales</h2><small>gil after market fees, newest first</small></div>',
  '<div class="scroll"><table><thead><tr><th>Item</th><th>When</th><th>Qty</th><th>Earned</th><th>Each</th><th>Seller</th></tr></thead>',
  '<tbody id="sales"></tbody></table></div><p class="empty" id="sEmpty" hidden>No sales yet. They appear here when a retainer sells while the seller is online.</p></section>',
  '<div class="foot"><span id="upd"></span><button class="btn ghost small" id="refresh">Refresh now</button></div>',
  '</main>',
  '<script>',
  'var KEY=__KEY__,DATA=__DATA__;',
  'function $(id){return document.getElementById(id)}',
  'function gil(n){return Math.round(n).toLocaleString()}',
  'function esc(s){return String(s).replace(/[&<>"\']/g,function(c){return{"&":"&amp;","<":"&lt;",">":"&gt;","\\"":"&quot;","\'":"&#39;"}[c]})}',
  'function when(ms){var d=new Date(ms);return d.toLocaleDateString(undefined,{month:"short",day:"numeric"})+" "+d.toLocaleTimeString(undefined,{hour:"2-digit",minute:"2-digit"})}',
  'function cost(p){return p.paid>0?p.paid:p.unitPrice*p.qty*1.05}',
  'function render(d){',
  ' DATA=d;var trip=d.purchases.filter(function(p){return p.at>=d.tripStart}).sort(function(a,b){return b.at-a.at});',
  ' var spent=trip.reduce(function(a,p){return a+cost(p)},0);',
  ' var sales=(d.sales||[]).filter(function(s){return s.at>=d.tripStart}).sort(function(a,b){return b.at-a.at});',
  ' var sold={},earned=0;sales.forEach(function(s){var k=s.itemId+":"+s.quality,o=sold[k]||(sold[k]={qty:0,net:0});o.qty+=s.qty;o.net+=s.net;earned+=s.net});',
  ' var rows=d.status.slice();',
  ' if(!rows.length){var agg={};trip.forEach(function(p){var k=p.itemId+":"+p.quality,r=agg[k]||(agg[k]={key:k,item:p.item+(p.quality==="HQ"?" (HQ)":""),want:0,bought:0,have:0,avgPaid:0,sell:0,profitEach:0,cost:0});r.bought+=p.qty;r.cost+=cost(p)});',
  '  rows=Object.keys(agg).map(function(k){var r=agg[k];r.avgPaid=r.cost/r.bought;return r})}',
  ' var want=0,bought=0,have=0,profit=0,known=false;',
  ' rows.forEach(function(r){want+=r.want;bought+=r.bought;have+=r.have+(sold[r.key]?sold[r.key].qty:0);if(r.sell>0){profit+=r.profitEach*r.bought;known=true}});',
  ' $("kSpent").textContent=gil(spent);$("kProfit").textContent=known?(profit>=0?"+":"−")+gil(Math.abs(profit)):"–";',
  ' $("kProfit").className=known?(profit>=0?"pos":"neg"):"";',
  ' var costOfSold=0;rows.forEach(function(r){var o=sold[r.key];if(o)costOfSold+=o.qty*(r.avgPaid||0)});var real=earned-costOfSold;',
  ' $("kEarned").textContent=gil(earned);$("kEarnedNote").textContent=sales.length?"earned from sales · profit "+(real>=0?"+":"−")+gil(Math.abs(real)):"gil earned from sales";',
  ' $("kBought").textContent=want?bought+" / "+want:String(bought);$("kRecv").textContent=bought?have+" / "+bought:String(have);',
  ' var pct=want?Math.min(100,Math.round(bought/want*100)):0;$("pBar").style.width=pct+"%";',
  ' $("pPct").textContent=want?pct+"% bought":"";$("pLabel").textContent=rows.length+" item"+(rows.length===1?"":"s")+" on the list";',
  ' var who=trip.length?trip[0].buyer:"";',
  ' $("sub").textContent=(d.tripStart?"Trip started "+when(d.tripStart):"No trip started yet")+(d.sellWorld?" · selling on "+d.sellWorld:"")+(who?" · buyer "+who.split("@")[0]:"");',
  ' $("iNote").textContent=d.status.length?"from the seller\'s game":"from purchases only (seller\'s game not connected yet)";',
  ' $("items").innerHTML=rows.map(function(r){',
  '  var hq=/\\(HQ\\)$/.test(r.item),name=r.item.replace(/ \\(HQ\\)$/,"");',
  '  var state=r.want&&r.have>=r.want?"<span class=\\"pill good\\">done</span>":r.sell>0&&r.profitEach<=0?"<span class=\\"pill bad\\">margin gone</span>":r.bought>r.have+(sold[r.key]?sold[r.key].qty:0)?"<span class=\\"pill gold\\">"+(r.bought-r.have-(sold[r.key]?sold[r.key].qty:0))+" on the way</span>":"";',
  '  var pe=r.sell>0?"<span class=\\""+(r.profitEach>=0?"pos":"neg")+"\\">"+(r.profitEach>=0?"+":"−")+gil(Math.abs(r.profitEach))+"</span>":"<span class=\\"mute\\">–</span>";',
  '  var ex=r.sell>0&&r.bought?"<span class=\\""+(r.profitEach>=0?"pos":"neg")+"\\">"+(r.profitEach>=0?"+":"−")+gil(Math.abs(r.profitEach*r.bought))+"</span>":"<span class=\\"mute\\">–</span>";',
  '  return "<tr><td>"+esc(name)+"<span class=\\"q"+(hq?" hq":"")+"\\">"+(hq?"HQ":"NQ")+"</span></td><td>"+(r.want||"–")+"</td><td>"+r.bought+"</td><td>"+r.have+"</td><td>"+(sold[r.key]?sold[r.key].qty:"–")+"</td><td>"+(r.avgPaid?gil(r.avgPaid):"–")+"</td><td>"+(r.sell?gil(r.sell):"–")+"</td><td>"+pe+"</td><td>"+ex+"</td><td>"+state+"</td></tr>"',
  ' }).join("");$("iEmpty").hidden=rows.length>0;',
  ' $("buys").innerHTML=trip.slice(0,60).map(function(p){var c=cost(p);',
  '  return "<tr><td>"+esc(p.item)+"<span class=\\"q"+(p.quality==="HQ"?" hq":"")+"\\">"+esc(p.quality)+"</span></td><td>"+when(p.at)+"</td><td>"+p.qty+"</td><td>"+gil(c)+(p.paid>0?"":"<span class=\\"mute\\">*</span>")+"</td><td>"+gil(c/p.qty)+"</td><td>"+esc(p.world)+"</td><td>"+esc(p.buyer.split("@")[0])+"</td></tr>"',
  ' }).join("");$("bEmpty").hidden=trip.length>0;',
  ' $("sales").innerHTML=sales.slice(0,60).map(function(s){',
  '  return "<tr><td>"+esc(s.item)+"<span class=\\"q"+(s.quality==="HQ"?" hq":"")+"\\">"+esc(s.quality)+"</span></td><td>"+when(s.at)+"</td><td>"+s.qty+"</td><td class=\\"pos\\">"+gil(s.net)+"</td><td>"+gil(s.net/s.qty)+"</td><td>"+esc(s.seller.split("@")[0])+"</td></tr>"',
  ' }).join("");$("sEmpty").hidden=sales.length>0;',
  ' chart(trip,sales);',
  ' $("upd").textContent="Updated "+new Date().toLocaleTimeString(undefined,{hour:"2-digit",minute:"2-digit"})+" · refreshes every minute"+(trip.some(function(p){return!(p.paid>0)})?" · * estimated with 5% buyer\'s tax":"");',
  '}',
  'function chart(buys,sales){',
  ' var ev=buys.map(function(p){return{t:p.at,s:cost(p),e:0}}).concat(sales.map(function(s){return{t:s.at,s:0,e:s.net}})).sort(function(a,b){return a.t-b.t});',
  ' $("cEmpty").hidden=ev.length>0;if(!ev.length){$("chart").innerHTML="";return}',
  ' var W=900,H=220,L=58,R=12,T=12,B=26,t0=ev[0].t,t1=Math.max(Date.now(),ev[ev.length-1].t),S=0,E=0,ps=[[t0,0]],pe=[[t0,0]];',
  ' ev.forEach(function(x){if(x.s){ps.push([x.t,S]);S+=x.s;ps.push([x.t,S])}if(x.e){pe.push([x.t,E]);E+=x.e;pe.push([x.t,E])}});',
  ' ps.push([t1,S]);pe.push([t1,E]);var top=Math.max(S,E,1);',
  ' function X(t){return L+(t1>t0?(t-t0)/(t1-t0):0)*(W-L-R)}function Y(v){return T+(1-v/top)*(H-T-B)}',
  ' function path(a){return a.map(function(p,i){return(i?"L":"M")+X(p[0]).toFixed(1)+" "+Y(p[1]).toFixed(1)}).join("")}',
  ' var g="";for(var i=0;i<=4;i++){var v=top*i/4;g+="<line x1=\\""+L+"\\" x2=\\""+(W-R)+"\\" y1=\\""+Y(v)+"\\" y2=\\""+Y(v)+"\\" stroke=\\"var(--line)\\"/><text x=\\""+(L-6)+"\\" y=\\""+(Y(v)+4)+"\\" text-anchor=\\"end\\">"+(v>=1e6?(v/1e6).toFixed(1)+"m":v>=1e3?Math.round(v/1e3)+"k":Math.round(v))+"</text>"}',
  ' g+="<text x=\\""+L+"\\" y=\\""+(H-6)+"\\">"+when(t0)+"</text><text x=\\""+(W-R)+"\\" y=\\""+(H-6)+"\\" text-anchor=\\"end\\">"+when(t1)+"</text>";',
  ' $("chart").innerHTML="<div class=\\"legend\\"><span><i style=\\"background:var(--jp)\\"></i>spent "+gil(S)+"</span><span><i style=\\"background:var(--good)\\"></i>earned "+gil(E)+"</span></div><svg viewBox=\\"0 0 "+W+" "+H+"\\">"+g+"<path d=\\""+path(ps)+"\\" fill=\\"none\\" stroke=\\"var(--jp)\\" stroke-width=\\"3\\" vector-effect=\\"non-scaling-stroke\\"/><path d=\\""+path(pe)+"\\" fill=\\"none\\" stroke=\\"var(--good)\\" stroke-width=\\"3\\" vector-effect=\\"non-scaling-stroke\\"/></svg>";',
  '}',
  'function load(){if(!window.google||!google.script)return;google.script.run.withSuccessHandler(render).withFailureHandler(function(e){$("upd").textContent="Couldn\'t refresh: "+e.message}).dashboardData(KEY)}',
  '$("refresh").onclick=load;render(DATA);setInterval(load,60000);',
  '</script>',
].join('\n');
