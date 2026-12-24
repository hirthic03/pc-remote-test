// A twelfth set, written on 24 December 2026 at 09:50, before any of these was tried. It is the last one: its first try is the honest figure for messages with several things in them.
const same = (h, ...want) => { const got = [...h.changed].sort(), all = want.flat().sort(); return JSON.stringify(got) === JSON.stringify(all); };
const line = (h, file, text) => h.text(file).split('\n').some((l) => l.includes(text));
const rep = (n) => `report-${String(n).padStart(2, '0')}.txt`;
export default [
  { q: 'Whats the cheapest offer, and when does the bond expire?', yes: /(Maju|171[, ]?200)[^]*30 (June|Jun) 2027/, home: (h) => same(h) },
  { q: 'Hey can you put the two offers and the bond together in a folder "Client papers" in Documents (copies pls, leave the originals), and also add "check client papers" at the end of my todo list. Thanks!', tap: 'yes', home: (h) => same(h, '+Documents/Client papers/Offer Maju Rev 2.docx', '+Documents/Client papers/Offer Binaan Jaya 2026-11.docx', '+Documents/Client papers/Performance bond Kota Emas.pdf', '*Desktop/todo.txt') && line(h, 'Desktop/todo.txt', 'check client papers') && line(h, 'Desktop/todo.txt', 'Renew the domain') },
  { q: 'Move the last 5 reports to my desktop.', tap: 'yes', home: (h) => same(h, ...[26, 27, 28, 29, 30].flatMap((n) => [`-Documents/Archive/${rep(n)}`, `+Desktop/${rep(n)}`])) },
  { q: 'Berapa saya belanja untuk November, tidak termasuk sewa?', yes: /872[.,]50?/, home: (h) => same(h) },
  { q: `1) rename notes.txt to office notes.txt
2) in it, change Monday to Tuesday
3) copy it to my desktop
4) delete reports 1, 2 and 3
5) tell me what is still on my todo list`, tap: 'yes', yes: /domain[^]*TNB|TNB[^]*domain/i, home: (h) => same(h, '-Documents/notes.txt', '+Documents/office notes.txt', '+Desktop/office notes.txt', ...[1, 2, 3].map((n) => `-Documents/Archive/${rep(n)}`)) && /Tuesday/.test(h.text('Documents/office notes.txt')) && /Tuesday/.test(h.text('Desktop/office notes.txt')) },
  { q: 'Do I have an insurance policy somewhere on this PC? If yes when does it end, if not just say no.', yes: /\bno\b|not (find|found)|did ?n.t find|could not/i, home: (h) => same(h) },
  { q: 'Write a short english email to Maju Bina: thank them for the offer, ask if they can go down to RM 165,000, and that we decide by 10 January. Save it as "mail to Maju.txt" on the desktop, dont send anything.', tap: 'yes', home: (h) => same(h, '+Desktop/mail to Maju.txt') && /165[, ]?000/.test(h.text('Desktop/mail to Maju.txt')) && /10 January|January 10/.test(h.text('Desktop/mail to Maju.txt')) && !/\[[^\]]*\]/.test(h.text('Desktop/mail to Maju.txt')) },
  { q: 'Compare the two offers in a small table here in the chat: name, price, valid until.', yes: /184[, ]?500[^]*171[, ]?200|171[, ]?200[^]*184[, ]?500/, home: (h) => same(h) },
  { q: 'Delete the supplier message, but first save its price for the steel pipe in a new file prices.txt in Documents.', tap: 'yes', home: (h) => same(h, '-Downloads/supplier message.txt', '+Documents/prices.txt') && /88\.40/.test(h.text('Documents/prices.txt')) },
  { q: 'அடுத்த வாரம் எனக்கு என்ன சந்திப்பு இருக்கிறது? எங்கே, எத்தனை மணிக்கு?', yes: /10[:.]30[^]*|Bangsar/, home: (h) => same(h) },
];
