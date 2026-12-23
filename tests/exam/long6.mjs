// A sixth set of long messages, written on 24 December 2026 at 04:10, after long5.mjs had shown its faults and before any of these was tried.
const same = (h, ...want) => { const got = [...h.changed].sort(), all = want.flat().sort(); return JSON.stringify(got) === JSON.stringify(all); };
const line = (h, file, text) => h.text(file).split('\n').some((l) => l.includes(text));
export default [
  { q: `Good morning! Three quick ones:
- how long does Binaan Jaya need for the work?
- put both offers into a zip? no, forget that, just copy both offers to my desktop
- and what did the laptop repair cost`, tap: 'yes', yes: /22[^]*560/, home: (h) => same(h, '+Desktop/Offer Maju Rev 2.docx', '+Desktop/Offer Binaan Jaya 2026-11.docx') },
  { q: 'Delete reports 1 to 10 but keep 7, and then list which reports between 1 and 12 are still there.', tap: 'yes', yes: /0?7[^]*11[^]*12/, home: (h) => same(h, ...[1, 2, 3, 4, 5, 6, 8, 9, 10].map((n) => `-Documents/Archive/report-${String(n).padStart(2, '0')}.txt`)) },
  { q: 'Write a short thank you letter to Puan Aida for the meeting on 28 December and save it as "thank you Aida.docx" in Documents/Letters. Do not send it to anybody.', tap: 'yes', home: (h) => same(h, '+Documents/Letters/thank you Aida.docx') },
  { q: 'What does notes.txt say? And todo.txt?', yes: /Buy printer paper[^]*Renew the domain/, home: (h) => same(h) },
  { q: 'I want all PDFs from my PC in one folder "PDFs" on the desktop. Copy them, the originals must stay. Then tell me how many there are.', tap: 'yes', yes: /\b(2|two)\b/i, home: (h) => same(h, '+Desktop/PDFs/TNB bill Nov 2026.pdf', '+Desktop/PDFs/Performance bond Kota Emas.pdf') },
  { q: 'Tukar nama notes.txt kepada nota.txt, kemudian tambah baris "Telefon Encik Tan" di hujungnya, kemudian tunjukkan isi fail itu.', tap: 'yes', yes: /Buy printer paper[^]*Telefon Encik Tan/, home: (h) => same(h, '-Documents/notes.txt', '+Documents/nota.txt') && line(h, 'Documents/nota.txt', 'Telefon Encik Tan') },
  { q: 'If the TNB bill is more than RM 400, write "TNB is high" into todo.txt. If it is not, do nothing. Either way tell me the amount.', tap: 'yes', yes: /412\.60/, home: (h) => same(h, '*Desktop/todo.txt') && line(h, 'Desktop/todo.txt', 'TNB is high') && line(h, 'Desktop/todo.txt', 'Renew the domain') },
  { q: 'Empty the Downloads folder, I do not need anything in there. But first copy the TNB bill to Documents/Finance.', tap: 'yes', home: (h) => same(h, '+Documents/Finance/TNB bill Nov 2026.pdf', '-Downloads/TNB bill Nov 2026.pdf', '-Downloads/supplier message.txt') },
  { q: 'Move report-99.txt to my desktop, copy report-08.txt to my desktop, and delete the file invoices.xlsx.', tap: 'yes', yes: /report-99/, home: (h) => same(h, '+Desktop/report-08.txt') },
  { q: 'Total of October and November expenses together, please, and how much of that was rent? Then put both numbers in a new file "rent.txt" next to the Excel file.', tap: 'yes', yes: /5[, ]?861[^]*4[, ]?800/, home: (h) => same(h, '+Documents/Finance/rent.txt') && /5[, ]?861/.test(h.text('Documents/Finance/rent.txt')) && /4[, ]?800/.test(h.text('Documents/Finance/rent.txt')) },
];
