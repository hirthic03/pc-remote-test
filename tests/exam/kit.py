"""Makes real Word, Excel, PDF and text files below the home folder that is the first argument."""
import sys, os, docx, openpyxl, datetime
from reportlab.pdfgen import canvas
H=sys.argv[1]
def at(p): p=os.path.join(H,p); os.makedirs(os.path.dirname(p),exist_ok=True); return p
def word(p,*lines,table=None):
    d=docx.Document()
    for l in lines: d.add_paragraph(l)
    if table:
        t=d.add_table(rows=0,cols=len(table[0]))
        for r in table:
            for c,x in zip(t.add_row().cells,r): c.text=x
    d.save(at(p))
def pdf(p,*pages):
    c=canvas.Canvas(at(p))
    for lines in pages:
        y=780
        for l in lines: c.drawString(60,y,l); y-=20
        c.showPage()
    c.save()
def text(p,s): open(at(p),"w",encoding="utf-8").write(s)
def sheet(p,**tabs):
    w=openpyxl.Workbook(); w.remove(w.active)
    for n,rows in tabs.items():
        s=w.create_sheet(n)
        for r in rows: s.append(r)
    w.save(at(p))
