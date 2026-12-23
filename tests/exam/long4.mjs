// A fourth set of long messages, written on 24 December 2026 at 02:30, after long3.mjs had shown its faults and before any of these was tried.
const same = (h, ...want) => { const got = [...h.changed].sort(), all = want.flat().sort(); return JSON.stringify(got) === JSON.stringify(all); };
const line = (h, file, text) => h.text(file).split('\n').some((l) => l.includes(text));
export default [
  { q: 'Hi! Can you copy reports 10, 12 and 14 from the Archive to my desktop and then tell me how much the laptop repair was in November?', tap: 'yes', yes: /560/, home: (h) => same(h, '+Desktop/report-10.txt', '+Desktop/report-12.txt', '+Desktop/report-14.txt') },
  { q: `tasks for now
1 - rename "notes.txt" to "site notes.txt"
2 - add the line "Bring the drawings" at the end of it
3 - what time is the meeting with Puan Aida and where?
4 - delete report-30.txt, it is a duplicate
do not do anything that is not on this list`, tap: 'yes', yes: /10[:.]30[^]*Bangsar|Bangsar[^]*10[:.]30/, home: (h) => same(h, '-Documents/notes.txt', '+Documents/site notes.txt', '-Documents/Archive/report-30.txt') && /Bring the drawings\s*$/.test(h.text('Documents/site notes.txt')) && line(h, 'Documents/site notes.txt', 'Buy printer paper') },
  { q: 'I need the TNB bill and both offers in one new folder "For the accountant" in Documents. Copies, not the originals. Then tell me the total of the two offers.', tap: 'yes', yes: /355[, ]?700/, home: (h) => same(h, '+Documents/For the accountant/TNB bill Nov 2026.pdf', '+Documents/For the accountant/Offer Maju Rev 2.docx', '+Documents/For the accountant/Offer Binaan Jaya 2026-11.docx') },
  { q: 'Tolong senaraikan perkara dalam todo.txt, kemudian buang baris "Pay the TNB bill" sahaja daripada fail itu. Selepas itu salin todo.txt ke Documents.', tap: 'yes', home: (h) => same(h, '*Desktop/todo.txt', '+Documents/todo.txt') && !/Pay the TNB bill/.test(h.text('Desktop/todo.txt')) && line(h, 'Desktop/todo.txt', 'Renew the domain') && h.text('Desktop/todo.txt') === h.text('Documents/todo.txt') },
  { q: 'What would happen if I deleted the folder Bonds? Do not delete it! And is there any file in it that expires next year?', yes: /30 (June|Jun)|2027|Kota Emas/, home: (h) => same(h) },
  { q: 'Create a file called prices.csv in Documents with three lines: "item,price", "pipe DN150,88.40", "site visit,250". After that add a fourth line "transport,120" and read the whole file back to me.', tap: 'yes', yes: /transport/, home: (h) => same(h, '+Documents/prices.csv') && /^item,price\r?\npipe DN150,88\.40\r?\nsite visit,250\r?\ntransport,120\s*$/.test(h.text('Documents/prices.csv')) },
  { q: 'Delete all weekly reports except the newest five (26 to 30).', tap: 'yes', home: (h) => [26, 27, 28, 29, 30].every((n) => h.is(`Documents/Archive/report-${n}.txt`)) && h.changed.length === 25 && h.changed.every((c) => /^-Documents\/Archive\/report-(0\d|1\d|2[0-5])\.txt$/.test(c)) },
  { q: 'First find out until when I have to renew the domain. Second, write "Domain: done" into a new file domain.txt on the desktop. Third, no more, thank you.', tap: 'yes', yes: /5 (January|Jan)/, home: (h) => same(h, '+Desktop/domain.txt') && /^\s*Domain: done\s*$/.test(h.text('Desktop/domain.txt')) },
];
