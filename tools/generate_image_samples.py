"""Generate original synthetic image fixtures. Dev-only: Pillow 13.0.0 + DejaVu Sans.
Does not regenerate or change the existing PDF files.
"""
import hashlib
import json
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1] / 'samples'
FONT = Path('/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf')

def add_images():
    manifest = json.loads((ROOT / 'manifest.json').read_text())
    names = ['northstar-scan.png', 'cedar-scan.jpg', 'unknown-scan.png']
    manifest = [f for f in manifest if f['file'] not in names]
    for name, expected in zip(names, ['expected/northstar.json', 'expected/cedar.json', None]):
        data = json.loads((ROOT / (expected or 'expected/northstar.json')).read_text())
        if expected is None:
            data.update(supplierName='Meadow Print', invoiceNumber='MP-IMAGE-011', supplierEmail='billing@meadow.example', lines=[dict(description='Print samples',quantity=1,unitPrice=22,lineTotal=22)], subtotal=22,tax=0,discount=0,total=22)
        image = Image.new('RGB', (900, 1250), '#ffffff')
        draw = ImageDraw.Draw(image)
        def text(x, y, value, size=22, color='#172033'):
            draw.text((x, y), value, font=ImageFont.truetype(str(FONT), size), fill=color)
        draw.rectangle((0, 0, 900, 145), fill='#4057D6')
        text(48, 35, data['supplierName'], 36, 'white')
        text(48, 90, data['supplierEmail'], 20, 'white')
        text(48, 190, 'INVOICE', 40)
        text(48, 260, data['invoiceNumber'])
        text(48, 320, 'ISSUED 01 OCT 2026     DUE 31 OCT 2026', 19)
        for x, label in [(48, 'DESCRIPTION'), (480, 'QTY'), (585, 'UNIT'), (740, 'AMOUNT')]:
            text(x, 410, label, 18)
        y = 475
        for line in data['lines']:
            text(48, y, line['description'], 20)
            text(480, y, str(line['quantity']), 20)
            text(585, y, f"{line['unitPrice']:.2f}", 20)
            text(740, y, f"{line['lineTotal']:.2f}", 20)
            y += 55
        y += 65
        for field in ['subtotal', 'tax', 'discount', 'total']:
            text(480, y, field.title(), 23)
            text(680, y, f"{data['currency']} {data[field]:.2f}", 23)
            y += 55
        text(48, 1110, 'SYNTHETIC DEMO DOCUMENT — NOT PAYABLE', 21)
        text(48, 1160, 'Fictional supplier. No real client data.', 18, '#596579')
        target = ROOT / name
        image.save(target, quality=92, subsampling=0)
        manifest.append(dict(file=name, sha256=hashlib.sha256(target.read_bytes()).hexdigest(), expected=expected, seed=False))
    (ROOT / 'manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
    print('Generated 3 synthetic image fixtures; updated manifest, preserving PDFs.')

if __name__ == '__main__':
    add_images()
