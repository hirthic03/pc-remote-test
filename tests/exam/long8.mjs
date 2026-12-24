// An eighth set, written on 24 December 2026 at 05:35, after long7.mjs had shown its first faults and before any of these was tried.
const same = (h, ...want) => { const got = [...h.changed].sort(), all = want.flat().sort(); return JSON.stringify(got) === JSON.stringify(all); };
const line = (h, file, text) => h.text(file).split('\n').some((l) => l.includes(text));
export default [
  { q: 'Copy the cheaper offer to my desktop and move the other one to the Archive.', tap: 'yes', home: (h) => same(h, '+Desktop/Offer Maju Rev 2.docx', '-Documents/Offers/Offer Binaan Jaya 2026-11.docx', '+Documents/Archive/Offer Binaan Jaya 2026-11.docx') },
  { q: `Todo for u:
* find out how many days are left to pay the tnb bill
* find out how many days are left until the domain runs out
* put the one that comes first at the top of todo.txt as "NEXT: ..."
nothing else pls`, tap: 'yes', yes: /TNB|domain/i, home: (h) => same(h, '*Desktop/todo.txt') && /^NEXT/m.test(h.text('Desktop/todo.txt')) && line(h, 'Desktop/todo.txt', 'Renew the domain') },
  { q: 'Move the lhdn letter, the bond and notes.txt to a new folder called Important on my desktop.', tap: 'yes', home: (h) => same(h, '-Documents/Letters/Surat LHDN Disember.docx', '-Documents/Bonds/Performance bond Kota Emas.pdf', '-Documents/notes.txt', '+Desktop/Important/Surat LHDN Disember.docx', '+Desktop/Important/Performance bond Kota Emas.pdf', '+Desktop/Important/notes.txt') },
  { q: 'How much would both offers cost together with 8% tax on top?', yes: /384[, ]?156/, home: (h) => same(h) },
  { q: 'Delete report-11.txt and report-12.txt. Then bring back report-12.txt.', tap: 'yes', home: (h) => same(h, '-Documents/Archive/report-11.txt') || same(h) },
  { q: 'Add these to my todo list: 1) call the bank 2) buy milk 3) send the report to Farid. Keep the numbers going.', tap: 'yes', home: (h) => same(h, '*Desktop/todo.txt') && /4\. [Cc]all the bank/.test(h.text('Desktop/todo.txt')) && /5\. [Bb]uy milk/.test(h.text('Desktop/todo.txt')) && /6\. [Ss]end the report to Farid/.test(h.text('Desktop/todo.txt')) && line(h, 'Desktop/todo.txt', '3. Pay the TNB bill') },
  { q: 'who is cheaper maju or binaan jaya and by how many percent', yes: /Maju[^]*(7[.,]\d+|7) ?%/, home: (h) => same(h) },
  { q: 'Archive folder: keep only the reports 25 to 30, the others can go.', tap: 'yes', home: (h) => same(h, ...Array.from({ length: 24 }, (_, i) => `-Documents/Archive/report-${String(i + 1).padStart(2, '0')}.txt`)) },
  { q: 'Jangan padam apa-apa. Cuma beritahu saya fail mana dalam Downloads yang boleh saya buang dan kenapa.', yes: /TNB|supplier|pembekal/i, home: (h) => same(h) },
  { q: 'Write "Meeting moved" in a new file called note for Aida.txt in Documents, show me the file, then rename it to Aida.txt, and tell me at the end where it is.', tap: 'yes', yes: /Meeting moved[^]*Aida\.txt/, home: (h) => same(h, '+Documents/Aida.txt') && /^\s*Meeting moved\s*$/.test(h.text('Documents/Aida.txt')) },
];
