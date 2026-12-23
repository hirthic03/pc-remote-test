"""Questions for the sorter that were written after its last change and never used to change it. Usage as sort.py."""
import sys, json, urllib.request
P=json.load(sys.stdin); port=sys.argv[1]
T={"talk":["How do I say good evening in Tamil?","What is 3.5 percent of 88,000?","Write a short apology for a late delivery","What does CIDB stand for?","Apa maksud retention sum?","Good night","Which is heavier, sand or cement?","Make this polite: send me the money"],
"files":["What is the sum of the three open invoices?","How much more does Lim ask for than Ong?","How many days of leave do Siti and Raju have left together?","What is 30 percent of the quotation from Goh Brothers?","Berapa jumlah hutang dua pelanggan itu?","How much do we pay for the internet in a whole year?","How fast must the lift company come when the lift is stuck?","How long does the painter have to finish?","What must the tenant pay when he leaves early?","How much notice must we give the landlord?","What happens if we pay the supplier late?","Within how many days must a claim be sent?","Who prepared the quotation for the clinic?","How much did Tan Brothers charge for scaffolding?","Bila insurans kereta tamat?","What is in the folder Photos?","Search my notes for the word generator","How many days of leave does the staff handbook give?","Which bank account number is on our invoice?","What did we agree with the plumber?","சம்பள பட்டியல் எங்கே?","Is the lorry road tax still valid?"],
"change":["Put the three scans into a new folder called Scans","Copy the handbook to my desktop","Tukar nama fail gaji kepada gaji 2026","Create a text file with this shopping list: milk, rice, eggs","Throw away the old quotations","Bring back the file you just deleted"],
"script":["Count the lines of all log files","Total the hours in all the timesheet CSVs","Find rows that appear in both customer lists"],
"screen":["Take a picture of the Excel window","What is written in the browser window?"],
"click":["Click on Cancel in that window"],
"admin":["Start the Windows Update service","Reboot the computer","Install Notepad++"],
"pc":["Is the processor busy?","How long has the PC been on?","Close Spotify","How many papers has the worker done?","Is Excel running?","Berapa suhu kad grafik?"]}
def send(b): return json.load(urllib.request.urlopen(urllib.request.Request(f'http://127.0.0.1:{port}/completion',json.dumps(b).encode(),{'Content-Type':'application/json'})))
send(dict(prompt=P["router"],n_predict=0,cache_prompt=True))
boxes=["talk"]+list(P["box"])
ok=n=0
for want,qs in T.items():
    for q in qs:
        r=send(dict(prompt=P["router"]+f"<|im_start|>user\nNewest message: {q}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n",n_predict=20,temperature=0,cache_prompt=True,json_schema={"type":"object","required":["box"],"additionalProperties":False,"properties":{"box":{"enum":boxes}}}))
        got=json.loads(r['content'])["box"]; n+=1; ok+=got==want
        if got!=want: print(f"BAD {want} -> {got}: {q}")
print(f"{ok} of {n}")
