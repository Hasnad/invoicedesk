"""Regenerate the original synthetic fixtures. Development-only: pip install reportlab==4.4.9."""
from pathlib import Path
from reportlab.pdfgen import canvas
from reportlab.lib.colors import HexColor
import json, hashlib

ROOT = Path(__file__).resolve().parents[1] / 'samples'
ROOT.mkdir(exist_ok=True)
(ROOT / 'expected').mkdir(exist_ok=True)
def invoice(supplier, email, number, currency, lines, subtotal, tax, discount, total):
    return dict(supplierName=supplier, supplierEmail=email, invoiceNumber=number,
      invoiceDate='2026-10-01', dueDate='2026-10-31', currency=currency, lines=[dict(description=d,quantity=q,unitPrice=p,lineTotal=t) for d,q,p,t in lines],
      subtotal=subtotal,tax=tax,discount=discount,total=total)
fixtures = {
 'northstar.pdf': invoice('Northstar Studio','billing@northstar.example','NS-2026-104','USD', [('Design consultation',2,125,250),('Asset preparation',1,50,50)],300,30,0,330),
 'harbor.pdf': invoice('Harbor Services','accounts@harbor.example','HS-2026-018','BDT',[('Workspace maintenance',3,1500,4500)],4500,225,100,4625),
 'cedar.pdf': invoice('Cedar Office','hello@cedar.example','CO-2026-072','EUR',[('Desk supplies',4,12.5,50)],50,10,0,65),
 'missing-supplier.pdf': invoice('','','MS-2026-009','GBP',[('Equipment servicing',1,80,80)],80,0,0,80),
 'unknown.pdf': invoice('Meadow Print','billing@meadow.example','MP-2026-011','USD',[('Print samples',1,22,22)],22,0,0,22)
}
manifest=[]
for name, data in fixtures.items():
    path=ROOT/name
    c=canvas.Canvas(str(path), pagesize=(595,842), invariant=1)
    c.setTitle('SYNTHETIC SAMPLE - '+data['invoiceNumber'])
    c.setAuthor('InvoiceDesk synthetic fixture generator')
    c.setFillColor(HexColor('#4057D6')); c.rect(0,740,595,102,fill=1,stroke=0)
    c.setFillColor(HexColor('#FFFFFF')); c.setFont('Helvetica-Bold',25);c.drawString(42,787,data['supplierName'] or 'Supplier not provided')
    c.setFont('Helvetica',11);c.drawString(42,766,data['supplierEmail'] or 'No supplier contact on document')
    c.setFillColor(HexColor('#172033'));c.setFont('Helvetica-Bold',28);c.drawString(42,687,'INVOICE')
    c.setFont('Helvetica',12);c.drawString(42,659,data['invoiceNumber'])
    c.setFont('Helvetica',10);c.drawString(42,619,'ISSUED  01 OCT 2026');c.drawString(315,619,'DUE  31 OCT 2026')
    c.setStrokeColor(HexColor('#DDE3ED'));c.line(42,598,553,598)
    c.setFont('Helvetica-Bold',10)
    for x,t in [(42,'DESCRIPTION'),(320,'QTY'),(384,'UNIT PRICE'),(495,'AMOUNT')]:c.drawString(x,571,t)
    y=537
    c.setFont('Helvetica',11)
    for line in data['lines']:
        c.drawString(42,y,line['description']);c.drawRightString(345,y,f"{line['quantity']:g}")
        c.drawRightString(443,y,f"{line['unitPrice']:,.2f}");c.drawRightString(551,y,f"{line['lineTotal']:,.2f}");y-=34
    c.line(42,y+10,553,y+10);y-=35
    for title,key in [('Subtotal','subtotal'),('Tax','tax'),('Discount','discount'),('Total due','total')]:
        if key=='total':c.setFont('Helvetica-Bold',15);c.setFillColor(HexColor('#4057D6'))
        c.drawString(330,y,title);c.drawRightString(553,y,f"{data['currency']} {data[key]:,.2f}");y-=31
    c.setFillColor(HexColor('#596579'));c.setFont('Helvetica',10)
    c.drawString(42,168,'Thank you. Payment terms: 30 days.')
    c.line(42,116,553,116);c.setFont('Helvetica-Bold',9);c.drawString(42,95,'SYNTHETIC DEMO DOCUMENT - NOT PAYABLE')
    c.setFont('Helvetica',9);c.drawString(42,77,'Fictional supplier. No real client data. InvoiceDesk fixture, page 1 of 1.')
    c.showPage();c.save()
    expected=None
    if name!='unknown.pdf':
        expected='expected/'+name.replace('.pdf','.json');(ROOT/expected).write_text(json.dumps(data,indent=2)+'\n')
    manifest.append(dict(file=name,sha256=hashlib.sha256(path.read_bytes()).hexdigest(),expected=expected))
(ROOT/'manifest.json').write_text(json.dumps(manifest,indent=2)+'\n')
print('Generated 5 synthetic PDF documents, 4 expected candidates, and hash manifest.')
from generate_image_samples import add_images
add_images()
