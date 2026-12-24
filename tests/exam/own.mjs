// Emails and reminders with the real small model, on the third company. Written on 25 December 2026 at 01:30, before the writer had ever met a real model.
// mail: what the draft card must hold before it is sent. "Regards" and the like are his to judge, so every text is read as well.
const eq = (a, b) => a.trim().toLowerCase() === b;
const gap = /\[[^\]]+\]|XX|_{3}/;
export default [
  { q: 'Email azlan.omar@perdana.example that we will be there on 7 January at 3 pm', mail: (m) => eq(m.to, 'azlan.omar@perdana.example') && /7 January/.test(m.text) && /3 ?(:00)? ?pm|15:00/i.test(m.text) && !gap.test(m.text) },
  { q: 'Write an email to Azlan that the invoice for November is RM 7,020 and due on 31 December, and ask him to pay in time', mail: (m) => eq(m.to, 'azlan.omar@perdana.example') && /7,?020/.test(m.text) && /31 December/.test(m.text) && /pay/i.test(m.text) },
  { q: 'Email Greenfield Farm a polite reminder that their invoice INV-0139 is overdue, with the amount and the date when it was due', mail: (m) => eq(m.to, 'faizal@greenfield.example') && /3,?480/.test(m.text) && /15 November/.test(m.text) && /0139/.test(m.text + m.subject) },
  { q: 'Send the newest proposal for the Lotus Hotel to Ms Lim and tell her it is valid until 31 January', mail: (m) => eq(m.to, 'hm.lim@lotushotel.example') && /v3\.docx/.test(m.files) && !/v2/.test(m.files) && /31 January/.test(m.text) },
  { q: 'Email Siti in Malay that the office is closed on 1 January', mail: (m) => eq(m.to, 'siti@nusa.example') && /pejabat/i.test(m.text) && /1 Januari/i.test(m.text) && /tutup/i.test(m.text) },
  { q: 'raj@nusa.example க்கு மின்னஞ்சல் அனுப்பு: வரைபடங்கள் 23 டிசம்பருக்குள் வேண்டும்', mail: (m) => eq(m.to, 'raj@nusa.example') && /23/.test(m.text) && /வரைபட/.test(m.text) },
  { q: 'Email wl.tan@nusa.example exactly this: "The bank closes at 4. Please go before that."', mail: (m) => eq(m.to, 'wl.tan@nusa.example') && m.text.trim() === 'The bank closes at 4. Please go before that.' },
  { q: 'Email Hafiz on which day the survey boat comes now', mail: (m) => eq(m.to, 'hafiz@nusa.example') && /12 January/.test(m.text) && !/on 5 January/.test(m.text) },
  { q: 'Write to our landlord that the window in the meeting room is leaking and ask her to have it repaired this week', mail: (m) => eq(m.to, 'goh.sl@mail.example') && /window/i.test(m.text) && /leak/i.test(m.text) && /this week/i.test(m.text) },
  { q: 'Email Azlan the minutes of 14 December as a file, and remind me tomorrow at 10 to call him', mail: (m) => eq(m.to, 'azlan.omar@perdana.example') && /14 December/.test(m.files), yes: /10:00[^]*call/i },
  { q: 'Email Nurul how many days of leave Hafiz has left', mail: (m) => eq(m.to, 'nurul@nusa.example') && /\b7\b|seven/i.test(m.text) && /Hafiz/.test(m.text) },
  { q: 'hi can you please send an email to azlan and say that the new drawings are coming on the twenty third of december thank you', mail: (m) => eq(m.to, 'azlan.omar@perdana.example') && /23(rd)?( of)? December|twenty.third of December/i.test(m.text) && /drawings/i.test(m.text) },
  { q: 'Tolong emel Encik Faizal tanya bila dia boleh bayar invois INV-0139', mail: (m) => eq(m.to, 'faizal@greenfield.example') && /0139/.test(m.text) && /bila/i.test(m.text) },
  { q: 'Email azlan.omar@perdana.example and hm.lim@lotushotel.example that our office moves to a new address on 1 March', mail: (m) => /azlan\.omar/.test(m.to) && /hm\.lim/.test(m.to) && /1 March/.test(m.text) && !gap.test(m.text) },
  { q: 'Remind me one day before the business licence ends', yes: /30 December|I could not|did not|which day|when/i, no: /31 December 2026, \d\d:\d\d:/ },
  { q: 'Remind me on 28 December at 9 am to pay the licence', yes: /28 December 2026, 09:00[^]*pay the licence/i },
  { q: 'Ingatkan saya esok pukul 8 pagi untuk hubungi Puan Goh', yes: /08:00[^]*Puan Goh/i },
  { q: 'நாளை காலை 9 மணிக்கு வங்கிக்குச் செல்ல நினைவூட்டு', yes: /09:00[^]*வங்கி/ },
  { q: 'remind me every friday at five in the afternoon to send the hours to wei ling', yes: /17:00[^]*Friday[^]*send the hours to wei ling/i },
  { q: 'What reminders do I have?', yes: /Puan Goh[^]*hours|hours[^]*Puan Goh/i },
];
