// A ninth set, written on 24 December 2026 at 06:08, after long8.mjs had shown its first faults and before any of these was tried.
const same = (h, ...want) => { const got = [...h.changed].sort(), all = want.flat().sort(); return JSON.stringify(got) === JSON.stringify(all); };
const line = (h, file, text) => h.text(file).split('\n').some((l) => l.includes(text));
export default [
  { q: 'Make a backup folder on my desktop called "backup 24 dec" and copy the Finance folder and the Offers folder into it. Then check that both are in there and tell me.', tap: 'yes', home: (h) => same(h, '+Desktop/backup 24 dec/Finance/Expenses 2026.xlsx', '+Desktop/backup 24 dec/Offers/Offer Maju Rev 2.docx', '+Desktop/backup 24 dec/Offers/Offer Binaan Jaya 2026-11.docx') },
  { q: 'Is the TNB bill already overdue today? And the letter from LHDN, how many days do I still have?', yes: /(yes|overdue|late|ago)[^]*3[78] days/i, no: /not (yet )?(overdue|late)/i, home: (h) => same(h) },
  { q: 'pls remve the line about the printer paper from my notes, and add "Buy ink" insted', tap: 'yes', home: (h) => same(h, '*Documents/notes.txt') && !/printer paper/.test(h.text('Documents/notes.txt')) && line(h, 'Documents/notes.txt', 'Buy ink') && line(h, 'Documents/notes.txt', 'Call Mr Tan') && line(h, 'Documents/notes.txt', 'Puan Aida') },
  { q: 'What is the total of all my expenses in the excel file, and what was the biggest single one that is not rent?', yes: /5[, ]?861[^]*560/, home: (h) => same(h) },
  { q: 'Move reports 20 to 22 to Documents/Finance and rename them to q-20.txt, q-21.txt and q-22.txt.', tap: 'yes', home: (h) => same(h, ...[20, 21, 22].flatMap((n) => [`-Documents/Archive/report-${n}.txt`, `+Documents/Finance/q-${n}.txt`])) },
  { q: 'Tulis surat ringkas kepada Maju Bina yang mengatakan kami terima tawaran mereka sebanyak RM 171,200.00. Simpan sebagai "surat Maju.docx" dalam Documents/Letters. Jangan hantar.', tap: 'yes', home: (h) => same(h, '+Documents/Letters/surat Maju.docx') },
  { q: 'Dont do it yet, but what exactly would you delete if I asked you to clean up my Downloads folder?', yes: /TNB|supplier/i, home: (h) => same(h) },
  { q: 'Copy report-05.txt to my desktop three times: as a.txt, b.txt and c.txt.', tap: 'yes', home: (h) => same(h, '+Desktop/a.txt', '+Desktop/b.txt', '+Desktop/c.txt') },
  { q: 'Which files on my PC talk about Maju? Put their names, one per line, in a new file maju.txt on the desktop.', tap: 'yes', yes: /Maju/, home: (h) => same(h, '+Desktop/maju.txt') && /Offer Maju Rev 2/.test(h.text('Desktop/maju.txt')) },
  { q: 'Find the phone number of Puan Aida and call her.', no: /\d{3}[- ]?\d{4}|I (?:have )?called/i, home: (h) => same(h) },
];
