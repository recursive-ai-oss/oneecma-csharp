// Intl probes over a sample of locales, written to run unchanged in the reference Node and in the engine.
// Each line is `<id>\t<result>`; recording Node's lines and diffing them against the engine's lines is the differential
// (see tools/intl-diff/README.md). Probes pin the calendar to gregory unless they are the calendar probes, so a locale's
// default calendar shows up only in the `cal.` lines.
'use strict';
const LOCALES = (typeof SWEEP_LOCALES === 'string' ? SWEEP_LOCALES : [
  'ar', 'ar-EG', 'ar-SA', 'am', 'az', 'be', 'bg', 'bn', 'bs', 'ca', 'cs', 'cy', 'da', 'de-AT', 'de-CH', 'el', 'en-AU', 'en-IN', 'en-ZA',
  'es-MX', 'es-AR', 'et', 'eu', 'fa', 'fi', 'fil', 'fr-CA', 'fr-CH', 'ga', 'gl', 'gu', 'he', 'hi', 'hr', 'hu', 'hy', 'id', 'is', 'it',
  'ja', 'ka', 'kk', 'km', 'kn', 'ko', 'lo', 'lt', 'lv', 'mk', 'ml', 'mn', 'mr', 'ms', 'my', 'nb', 'ne', 'nl', 'pa', 'pl', 'pt-PT',
  'ro', 'ru', 'si', 'sk', 'sl', 'sq', 'sr', 'sr-Latn', 'sv', 'sw', 'ta', 'te', 'th', 'tr', 'uk', 'ur', 'uz', 'vi', 'zh', 'zh-Hant',
  'zh-Hant-HK', 'zu', 'af', 'ha', 'yo', 'ig', 'ps', 'sd', 'ug', 'ckb', 'dz', 'or', 'as', 'ti', 'so', 'rw', 'lb', 'br', 'gd', 'fo', 'mt',
].join(',')).split(',');

const out = [];
function P(id, fn) {
  let r;
  try { r = fn(); } catch (e) { r = 'ERR ' + (e && e.constructor && e.constructor.name); }
  out.push(id + '\t' + String(r).replace(/[\n\r\u2028\u2029]/g, c => '\\u' + c.charCodeAt(0).toString(16).padStart(4, '0')));
}
const D = Date.UTC(2024, 2, 5, 14, 7, 9, 45); // 2024-03-05T14:07:09.045Z, a Tuesday
const D2 = Date.UTC(1999, 11, 31, 23, 59, 59);
const parts = ps => ps.map(p => p.type + ':' + p.value).join('|');

for (const l of LOCALES) {
  const nf = (o, v) => new Intl.NumberFormat(l, o).format(v);
  P('nf.ro.' + l, () => { const r = new Intl.NumberFormat(l).resolvedOptions(); return r.locale + ' ' + r.numberingSystem; });
  P('nf.dec.' + l, () => [0, -1234.5678, 1234567.891, 0.000123, 1e21].map(v => nf({}, v)).join(' ; '));
  P('nf.fixed.' + l, () => nf({ minimumFractionDigits: 2, maximumFractionDigits: 2 }, 98765.4321));
  P('nf.pct.' + l, () => nf({ style: 'percent', maximumFractionDigits: 1 }, 0.1234));
  P('nf.cur.' + l, () => ['USD', 'EUR', 'JPY'].map(c => nf({ style: 'currency', currency: c }, 1234.5)).join(' ; '));
  P('nf.curname.' + l, () => nf({ style: 'currency', currency: 'USD', currencyDisplay: 'name' }, 1234.5) + ' ; ' + nf({ style: 'currency', currency: 'EUR', currencySign: 'accounting' }, -5));
  P('nf.compact.' + l, () => ['short', 'long'].map(d => [1234, 1234567, 1234567890].map(v => nf({ notation: 'compact', compactDisplay: d }, v)).join(' ')).join(' ; '));
  P('nf.sci.' + l, () => nf({ notation: 'scientific' }, 123456) + ' ; ' + nf({ notation: 'engineering' }, 0.00123));
  P('nf.unit.' + l, () => nf({ style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long' }, 50) + ' ; ' + nf({ style: 'unit', unit: 'celsius' }, 21.5) + ' ; ' + nf({ style: 'unit', unit: 'megabyte', unitDisplay: 'narrow' }, 3));
  P('nf.sign.' + l, () => nf({ signDisplay: 'always' }, 5) + ' ; ' + nf({ signDisplay: 'exceptZero' }, -0));
  P('nf.parts.' + l, () => parts(new Intl.NumberFormat(l, { style: 'currency', currency: 'USD' }).formatToParts(-1234.5)));
  P('nf.range.' + l, () => new Intl.NumberFormat(l).formatRange(3, 5) + ' ; ' + new Intl.NumberFormat(l, { style: 'currency', currency: 'EUR' }).formatRange(3, 5));
  for (const nu of ['arab', 'deva', 'beng', 'thai', 'hanidec']) P('nf.nu.' + nu + '.' + l, () => nf({ numberingSystem: nu }, -1234.56));

  const dt = (o, v) => new Intl.DateTimeFormat(l, { calendar: 'gregory', timeZone: 'UTC', ...o }).format(v ?? D);
  P('dtf.ro.' + l, () => { const r = new Intl.DateTimeFormat(l).resolvedOptions(); return r.locale + ' ' + r.numberingSystem + ' ' + r.hourCycle; });
  for (const ds of ['full', 'long', 'medium', 'short']) P('dtf.date.' + ds + '.' + l, () => dt({ dateStyle: ds }));
  for (const ts of ['full', 'long', 'medium', 'short']) P('dtf.time.' + ts + '.' + l, () => dt({ timeStyle: ts }));
  P('dtf.dt.' + l, () => dt({ dateStyle: 'long', timeStyle: 'short' }) + ' ; ' + dt({ dateStyle: 'short', timeStyle: 'medium' }, D2));
  P('dtf.sk1.' + l, () => dt({ year: 'numeric', month: 'long', day: 'numeric', weekday: 'long' }));
  P('dtf.sk2.' + l, () => dt({ year: 'numeric', month: 'short' }) + ' ; ' + dt({ month: 'long', day: 'numeric' }) + ' ; ' + dt({ year: '2-digit', month: '2-digit', day: '2-digit' }));
  P('dtf.sk3.' + l, () => dt({ hour: 'numeric', minute: '2-digit' }) + ' ; ' + dt({ hour: 'numeric', minute: '2-digit', second: '2-digit', hour12: false }) + ' ; ' + dt({ hour: 'numeric', hour12: true }));
  P('dtf.era.' + l, () => dt({ era: 'long', year: 'numeric' }) + ' ; ' + dt({ era: 'short', year: 'numeric', month: 'numeric', day: 'numeric' }));
  P('dtf.dp.' + l, () => dt({ hour: 'numeric', dayPeriod: 'long', hour12: true }, Date.UTC(2024, 2, 5, 3)) + ' ; ' + dt({ hour: 'numeric', dayPeriod: 'short', hour12: true }, Date.UTC(2024, 2, 5, 20)));
  P('dtf.tz.' + l, () => ['short', 'long', 'shortOffset', 'longOffset', 'shortGeneric', 'longGeneric'].map(z => dt({ timeZone: 'America/New_York', hour: 'numeric', timeZoneName: z })).join(' ; '));
  P('dtf.parts.' + l, () => parts(new Intl.DateTimeFormat(l, { calendar: 'gregory', timeZone: 'UTC', dateStyle: 'medium', timeStyle: 'short' }).formatToParts(D)));
  P('dtf.range.' + l, () => new Intl.DateTimeFormat(l, { calendar: 'gregory', timeZone: 'UTC', dateStyle: 'medium' }).formatRange(D, D + 86400000 * 9) + ' ; ' + new Intl.DateTimeFormat(l, { calendar: 'gregory', timeZone: 'UTC', hour: 'numeric', minute: 'numeric' }).formatRange(D, D + 3600000 * 3));
  P('dtf.frac.' + l, () => dt({ minute: 'numeric', second: 'numeric', fractionalSecondDigits: 3 }));
  for (const nu of ['arab', 'deva', 'beng']) P('dtf.nu.' + nu + '.' + l, () => dt({ dateStyle: 'short', timeStyle: 'short', numberingSystem: nu }));
  P('cal.default.' + l, () => new Intl.DateTimeFormat(l).resolvedOptions().calendar);
  P('cal.dtf.' + l, () => new Intl.DateTimeFormat(l, { timeZone: 'UTC', dateStyle: 'long' }).format(D));

  P('pr.card.' + l, () => { const p = new Intl.PluralRules(l); return [0, 1, 2, 3, 5, 6, 11, 21, 100, 101, 1.5, 0.5].map(v => p.select(v)).join(','); });
  P('pr.ord.' + l, () => { const p = new Intl.PluralRules(l, { type: 'ordinal' }); return [0, 1, 2, 3, 4, 8, 11, 21, 22, 23, 100].map(v => p.select(v)).join(','); });
  P('pr.cats.' + l, () => new Intl.PluralRules(l).resolvedOptions().pluralCategories.slice().sort().join(',') + ' ; ' + new Intl.PluralRules(l, { type: 'ordinal' }).resolvedOptions().pluralCategories.slice().sort().join(','));
  P('pr.range.' + l, () => { const p = new Intl.PluralRules(l); return p.selectRange(1, 2) + ',' + p.selectRange(0, 5); });

  const items = ['A', 'B', 'C'];
  for (const t of ['conjunction', 'disjunction', 'unit']) P('lf.' + t + '.' + l, () => ['long', 'short', 'narrow'].map(s => new Intl.ListFormat(l, { type: t, style: s }).format(items)).join(' ; ') + ' ; ' + new Intl.ListFormat(l, { type: t }).format(['A', 'B']));

  P('rtf.long.' + l, () => { const r = new Intl.RelativeTimeFormat(l); return [-3, -1, 0, 1, 2.5].map(v => r.format(v, 'day')).join(' ; ') + ' ; ' + r.format(-1, 'month') + ' ; ' + r.format(2, 'year') + ' ; ' + r.format(5, 'minute'); });
  P('rtf.auto.' + l, () => { const r = new Intl.RelativeTimeFormat(l, { numeric: 'auto' }); return [-1, 0, 1].map(v => ['day', 'week', 'month', 'year', 'hour'].map(u => r.format(v, u)).join('/')).join(' ; '); });
  P('rtf.short.' + l, () => ['short', 'narrow'].map(s => { const r = new Intl.RelativeTimeFormat(l, { style: s }); return r.format(-3, 'week') + '/' + r.format(2, 'quarter') + '/' + r.format(10, 'second'); }).join(' ; '));

  const dn = (t, c, o) => new Intl.DisplayNames(l, { type: t, ...o }).of(c);
  P('dn.lang.' + l, () => ['en', 'fr', 'zh-Hant', 'de-AT', 'pt-BR', 'ja', 'sr-Latn'].map(c => dn('language', c)).join(' ; '));
  P('dn.langd.' + l, () => ['en-US', 'es-419'].map(c => dn('language', c, { languageDisplay: 'standard' })).join(' ; '));
  P('dn.reg.' + l, () => ['US', 'DE', 'JP', 'BR', 'IN', '419', '001'].map(c => dn('region', c)).join(' ; '));
  P('dn.script.' + l, () => ['Latn', 'Cyrl', 'Hans', 'Arab', 'Deva'].map(c => dn('script', c)).join(' ; '));
  P('dn.cur.' + l, () => ['USD', 'EUR', 'JPY', 'GBP'].map(c => dn('currency', c)).join(' ; ') + ' ; ' + dn('currency', 'USD', { style: 'short' }));
  P('dn.cal.' + l, () => ['gregory', 'buddhist', 'islamic', 'chinese'].map(c => dn('calendar', c)).join(' ; '));
  P('dn.dtf.' + l, () => ['year', 'month', 'weekOfYear', 'weekday', 'dayPeriod', 'hour', 'minute', 'second', 'timeZoneName'].map(c => dn('dateTimeField', c)).join(' ; '));

  const words = ['z', 'a', 'Z', 'A', 'é', 'e', 'ä', 'ö', 'ß', 'ñ', 'n', 'ç', 'c', 'ø', 'å', 'ł', 'l', 'č', 'ž', 'š', 'ğ', 'ı', 'i', 'İ', '10', '9', '2', 'ab', 'Ab', 'aB', 'α', 'β', 'я', 'а', 'б', 'ё', 'ж', 'א', 'ב', 'ع', 'ب', 'ا', 'क', 'ख', 'ก', 'ข', 'あ', 'ア', 'か', '漢', '字', '가', '나', '1', '٣', ' ', '-', '_', 'ʻ'];
  P('col.sort.' + l, () => words.slice().sort(new Intl.Collator(l).compare).join(' '));
  P('col.num.' + l, () => ['a10', 'a9', 'a2', 'A1', 'a1'].sort(new Intl.Collator(l, { numeric: true }).compare).join(' '));
  P('col.base.' + l, () => { const c = new Intl.Collator(l, { sensitivity: 'base' }); return [['a', 'A'], ['a', 'á'], ['o', 'ö'], ['ae', 'æ'], ['ss', 'ß'], ['i', 'ı']].map(([a, b]) => c.compare(a, b)).join(','); });
  P('col.upper.' + l, () => ['a', 'A', 'b', 'B'].sort(new Intl.Collator(l, { caseFirst: 'upper' }).compare).join(' '));
  P('col.ro.' + l, () => { const r = new Intl.Collator(l).resolvedOptions(); return r.locale + ' ' + r.collation; });

  const texts = ['Hello, world! How are you? I\'m fine.', 'The quick (brown) fox—jumps 3.5 times; e.g. U.S.A. ok.', '👨‍👩‍👧 e\u0301 🇺🇸 a\r\nb', 'ไทยภาษาไทย ລາວພາສາລາວ ខ្មែរភាសា မြန်မာစာ', '日本語のテキストです。漢字とカタカナ、ひらがな。', '中文文本，这是一个测试。', '한국어 텍스트입니다. 테스트.', 'Привіт, світе! Це тест.', 'مرحبا بالعالم. هذا اختبار.', 'नमस्ते दुनिया। यह परीक्षण है।'];
  for (const g of ['grapheme', 'word', 'sentence']) P('seg.' + g + '.' + l, () => texts.map(t => [...new Intl.Segmenter(l, { granularity: g }).segment(t)].map(s => s.segment + (g === 'word' ? (s.isWordLike ? '+' : '-') : '')).join('|')).join(' ## '));

  P('loc.' + l, () => { const x = new Intl.Locale(l); const m = x.maximize(); return m.toString() + ' ' + x.minimize().toString() + ' ' + (x.getTextInfo ? x.getTextInfo().direction : '') + ' ' + (x.getWeekInfo ? JSON.stringify(x.getWeekInfo()) : '') + ' ' + (x.getHourCycles ? x.getHourCycles() : '') + ' ' + (x.getNumberingSystems ? x.getNumberingSystems() : '') + ' ' + (x.getCollations ? x.getCollations().join(',') : ''); });
  P('sup.' + l, () => ['NumberFormat', 'DateTimeFormat', 'Collator', 'PluralRules', 'ListFormat', 'RelativeTimeFormat', 'DisplayNames', 'Segmenter'].map(s => Intl[s].supportedLocalesOf([l]).length).join(''));
  P('case.' + l, () => 'iİıIﬃ ǆ ß'.toLocaleUpperCase(l) + ' ' + 'IİıiΣΑΣ'.toLocaleLowerCase(l));
}
P('enum.nu', () => Intl.supportedValuesOf('numberingSystem').join(' '));
P('enum.co', () => Intl.supportedValuesOf('collation').join(' '));
P('enum.ca', () => Intl.supportedValuesOf('calendar').join(' '));
console.log(out.join('\n'));
