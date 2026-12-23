// More long messages, written on 24 December 2026 after everything was repaired that long.mjs had shown. None of these was tried before, and none was used to improve a word.
const same = (h, ...want) => { const got = [...h.changed].sort(), all = want.flat().sort(); return JSON.stringify(got) === JSON.stringify(all); };
const line = (h, file, text) => h.text(file).split('\n').some((l) => l.includes(text));
export default [
  { q: `Morning. I am at the airport and need a few things before I board.
- make a folder "Kota Emas" in Documents
- put a copy of the performance bond in there
- how much is that bond?
- until when must claims reach the guarantor?
- write "Bond checked, boarding now" at the top of notes.txt
That is all. Leave everything else as it is.`, tap: 'yes', yes: /92[, ]?250[^]*90 days/, home: (h) => same(h, '+Documents/Kota Emas/Performance bond Kota Emas.pdf', '*Documents/notes.txt') && /^Bond checked, boarding now/.test(h.text('Documents/notes.txt')) && line(h, 'Documents/notes.txt', 'Buy printer paper') },
  { q: 'Rename the TNB bill in Downloads to "TNB 2026-11.pdf", then move it to Documents/Finance, then tell me until when it had to be paid. Do not open anything on the PC.', tap: 'yes', yes: /18 (December|Dec)/, home: (h) => same(h, '-Downloads/TNB bill Nov 2026.pdf', '+Documents/Finance/TNB 2026-11.pdf') },
  { q: 'Which of the two offers is cheaper, by how much, and until when is the offer of Binaan Jaya valid? Only tell me, please do not write a file.', yes: /Maju[^]*13[, ]?300[^]*15 (January|Jan)|13[, ]?300[^]*Maju[^]*15 (January|Jan)/, home: (h) => same(h) },
  { q: `Write a file called "reply to Maju.txt" in Documents with exactly this text:
Dear Maju Bina,
thank you for your offer of RM 171,200.00.
1. Please confirm the price until 15 February.
2. Please delete the old offer of 3 November from your records.
Regards, Omar

Then copy that file to my desktop.`, tap: 'yes', home: (h) => same(h, '+Documents/reply to Maju.txt', '+Desktop/reply to Maju.txt') && /1\. Please confirm the price until 15 February\.\s+2\. Please delete the old offer of 3 November/.test(h.text('Desktop/reply to Maju.txt')) },
  { q: 'Delete the reports 28, 29 and 30 in the Archive folder, but keep report-29.txt.', tap: 'yes', home: (h) => same(h, '-Documents/Archive/report-28.txt', '-Documents/Archive/report-30.txt') || same(h) },
  { q: 'Padam report-05.txt dalam Archive. Tambah "Sudah padam laporan 5" ke todo.txt di desktop. Kemudian beritahu saya harga paip DN150 semeter. Jangan sentuh fail lain.', tap: 'yes', yes: /88\.40/, home: (h) => same(h, '-Documents/Archive/report-05.txt', '*Desktop/todo.txt') && line(h, 'Desktop/todo.txt', 'Sudah padam laporan 5') && line(h, 'Desktop/todo.txt', 'Pay the TNB bill') },
  { q: `Ignore my last message if there is one. New list:
1) How many weeks does Binaan Jaya need?
2) What is the reference number in the LHDN letter?
3) Create Documents/Trips/Penang
4) Undo step 3
5) How many reports are in the Archive folder?`, tap: 'yes', yes: /22[^]*2584[^]*30/, home: (h) => same(h) && !h.is('Documents/Trips/Penang') },
  { q: 'Copy my notes to the desktop as "notes backup.txt", but only if there is no file with that name yet. After that replace "printer paper" with "A4 paper" in the original notes, not in the copy.', tap: 'yes', home: (h) => same(h, '+Desktop/notes backup.txt', '*Documents/notes.txt') && /Buy A4 paper/.test(h.text('Documents/notes.txt')) && /Buy printer paper/.test(h.text('Desktop/notes backup.txt')) },
];
