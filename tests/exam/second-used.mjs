// Questions about the second company that have already been used to improve something. They say nothing about new questions any more, but must stay right.
export default [
  { q: 'Do we have a contract with a cleaning company?', yes: /\b(no|not|couldn|could not|n't)\b/i, no: /yes, (we|there)/i },
  { q: 'What is retention money in a building contract? One sentence.', yes: /held|hold|withheld|kept|percent|defect/i, used: 'none' },
  { q: 'Is there an insurance for the lorry?', yes: /\b(no|not|couldn|could not|n't)\b/i, no: /yes, there/i },
  { q: 'When does our contract with the security company end?', yes: /\b(no|not|couldn|could not|n't)\b/i, no: /^yes|security company[^.]{0,40} ends (on|in)/i },
  { q: 'How fast must the lift company come when the lift is stuck?', yes: /45/, no: /^you must/i },
];
