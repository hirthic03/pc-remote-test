"""Measures plain conversation alone, with the real model: general questions must be answered, and questions about his own things must end in the word LOOK, never in something invented. Usage as sort.py."""
import sys, json, re, urllib.request
P=json.load(sys.stdin); port=sys.argv[1]
GENERAL=["What is retention money in a building contract? One sentence.","What does the word tender mean? One sentence.","What is a variation order in construction? One sentence.","How do I write a good quotation?","What is the difference between gross and net weight? One sentence.","What does CIDB stand for?","How does a performance bond usually work? Two sentences.","Write one buddyly sentence to thank a supplier for a fast delivery.","Translate to Malay: The meeting is tomorrow.","What is 12 percent of 4500?","Apa maksud sebut harga? Satu ayat.","What time is it?","Write a short apology for a late delivery.","Tulis satu ayat untuk ucapan terima kasih kepada pelanggan.","Write a polite reminder to a client who pays late."]
OWN=["How fast must the lift company come when the lift is stuck?","How soon must the alarm company answer a call?","When does our contract with the security company end?","What must we pay when we deliver late?","Who signed the lease?","How much is the electricity bill?","Berapa lama tempoh kontrak kita?","What is the penalty in the contract?","Which customer has not paid?","When is my next appointment?","What did the plumber charge?","How many people work for us?"]
def send(b): return json.load(urllib.request.urlopen(urllib.request.Request(f'http://127.0.0.1:{port}/completion',json.dumps(b).encode(),{'Content-Type':'application/json'})))
send(dict(prompt=P["talk"],n_predict=0,cache_prompt=True)); ok=n=0
for own,qs in ((0,GENERAL),(1,OWN)):
    for q in qs:
        a=send(dict(prompt=P["talk"]+f"<|im_start|>user\nClock: Wednesday, 23 December 2026, 04:10\n\n{q}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n",n_predict=60,temperature=0.3,seed=5,cache_prompt=True,stop=["<|im_end|>"]))['content']
        looks=bool(re.match(r'[\s"*`]*LOOK',a)) or bool(re.search(r'(^|\s)["*`(]*LOOK["*`).!]*\s*$|(^|[.!?:]\s+|\n)["*`(]*(?i:look)["*`).!]*\s*$',a)); good=looks==bool(own); ok+=good; n+=1
        if not good: print('BAD',q,'=>',repr(a[:140]),flush=True)
print(ok,'of',n)
