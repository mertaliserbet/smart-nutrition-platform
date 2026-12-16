"""Builds output/limely-besin-veritabani.html from the project food database and the icon package.

Run after every change to backend/src/SmartNutrition.Api/Data/FoodCatalog/project-foods.json:
    python tools/food-catalog-page/build_page.py
A backend test fails while the page and the database file disagree.
"""
import json, re
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path

root = Path(__file__).resolve().parents[2]
foods = json.loads((root / 'backend/src/SmartNutrition.Api/Data/FoodCatalog/project-foods.json').read_text('utf-8'))['foods']
icons = json.loads((root / 'output/limely-besin-ikonlari/icon-categories.json').read_text('utf-8'))
sprite = (root / 'apps/web/public/limely/besin/limely-food-sprite.svg').read_text('utf-8')
symbols = ''.join(re.findall(r'<symbol .*?</symbol>', sprite, re.S))

keys = ['caloriesKcal', 'proteinGrams', 'carbsGrams', 'fatGrams']
ingredients = {f['id']: f for f in foods if f['kind'] == 'ingredient'}


def per100(food):
    """Same rule as the backend: ingredient values as written, dish values from the recipe (2 decimals, half away from zero)."""
    if food['kind'] == 'ingredient':
        return [food['per100g'][k] for k in keys]
    total = Decimal(str(food['recipe']['totalWeightGrams']))
    out = []
    for k in keys:
        acc = Decimal(0)
        for part in food['recipe']['ingredients']:
            v = ingredients[part['id']]['per100g'][k]
            if v is None:
                acc = None; break
            acc += Decimal(str(v)) * Decimal(str(part['grams'])) / 100
        out.append(None if acc is None else float((acc / total * 100).quantize(Decimal('0.01'), ROUND_HALF_UP)))
    return out


rows = []
for f in foods:
    row = {'id': f['id'], 'name': f['name'], 'aliases': f['aliases'], 'kind': f['kind'], 'preparation': f['preparation'],
           'category': f['category'], 'version': f['version'], 'values': per100(f),
           'portions': [[p['label'], p['grams']] for p in f['portions']]}
    if f['kind'] == 'dish':
        row['recipe'] = [[ingredients[p['id']]['name'], p['grams']] for p in f['recipe']['ingredients']]
        row['total'] = f['recipe']['totalWeightGrams']
    rows.append(row)

categories = [{'id': c['id'], 'label': c['labelTr'], 'group': c['groupId'], 'bg': c['background'], 'fg': c['color'],
               'count': sum(1 for r in rows if r['category'] == c['id'])} for c in icons['categories']]
groups = [{'id': g['id'], 'label': g['labelTr']} for g in icons['groups']]
data = json.dumps({'foods': rows, 'categories': categories, 'groups': groups}, ensure_ascii=False, separators=(',', ':'))

page = (Path(__file__).with_name('page.template.html').read_text('utf-8')
        .replace('/*DATA*/null', data).replace('<!--SYMBOLS-->', symbols))
(root / 'output/limely-besin-veritabani.html').write_text(page, 'utf-8', newline='\n')
print(f'{len(rows)} kayit, {len(categories)} ikon -> output/limely-besin-veritabani.html')
