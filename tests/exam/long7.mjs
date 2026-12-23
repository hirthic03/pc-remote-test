// A seventh set, written on 24 December 2026 at 05:00, after long6.mjs had shown its faults and before any of these was tried. Typed the way people type on a phone.
const same = (h, ...want) => { const got = [...h.changed].sort(), all = want.flat().sort(); return JSON.stringify(got) === JSON.stringify(all); };
const line = (h, file, text) => h.text(file).split('\n').some((l) => l.includes(text));
export default [
  { q: 'pls coppy the tnb bill to my dekstop and delte report 9 and 10 frm the archive. dont toch anything else', tap: 'yes', home: (h) => same(h, '+Desktop/TNB bill Nov 2026.pdf', '-Documents/Archive/report-09.txt', '-Documents/Archive/report-10.txt') },
  { q: 'ok so first whats the date of the meeting with puan aida, then add "Prepare slides for Puan Aida" to my todo list and then rename the todo file to todo december.txt', tap: 'yes', yes: /28 (December|Dec)/, home: (h) => same(h, '-Desktop/todo.txt', '+Desktop/todo december.txt') && line(h, 'Desktop/todo december.txt', 'Prepare slides for Puan Aida') && line(h, 'Desktop/todo december.txt', 'Renew the domain') },
  { q: 'Make 3 folders in Documents: Jan 2027, Feb 2027 and Mar 2027. Put report 1 in the first, report 2 in the second and report 3 in the third one (copies).', tap: 'yes', home: (h) => same(h, '+Documents/Jan 2027/report-01.txt', '+Documents/Feb 2027/report-02.txt', '+Documents/Mar 2027/report-03.txt') },
  { q: 'Delete the offer that is more expensive.', tap: 'yes', home: (h) => same(h, '-Documents/Offers/Offer Binaan Jaya 2026-11.docx') || same(h) },
  { q: 'What did I spend on the laptop, when, and is that more than the internet for a whole year? Dont write anything, just tell me.', yes: /560[^]*(2[, ]?268|less|not|no)/i, home: (h) => same(h) },
  { q: 'Replace "Mr Tan" with "Mr Lim" in notes.txt and in todo.txt.', tap: 'yes', home: (h) => same(h, '*Documents/notes.txt') && line(h, 'Documents/notes.txt', 'Call Mr Lim about') },
  { q: 'Write me a summary of both offers in a Word file "offers summary.docx" in the Offers folder. It must have both prices in it.', tap: 'yes', home: (h) => same(h, '+Documents/Offers/offers summary.docx') },
  { q: 'Is my rent the same in october and november? if yes write "same rent" into check.txt on the desktop, if no write "rent changed".', tap: 'yes', yes: /same|yes/i, home: (h) => same(h, '+Desktop/check.txt') && /^\s*same rent\s*$/i.test(h.text('Desktop/check.txt')) },
  { q: 'Undo everything you did.', tap: 'yes', home: (h) => same(h) },
  { q: 'Kemaskan Downloads: pindahkan bil TNB ke Documents/Finance dan padam mesej pembekal. Lepas tu beritahu saya apa yang tinggal dalam Downloads.', tap: 'yes', home: (h) => same(h, '-Downloads/TNB bill Nov 2026.pdf', '+Documents/Finance/TNB bill Nov 2026.pdf', '-Downloads/supplier message.txt') },
];
