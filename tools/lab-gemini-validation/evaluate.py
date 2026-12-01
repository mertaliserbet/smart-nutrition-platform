"""Scores server-projected values against immutable, independently authored gold.

No model/local numeric parser is used for scoring. Alignment uses names/order only.
Never writes inputs, gold, recorded responses or previous evaluation directories.
"""
from pathlib import Path
from decimal import Decimal
from collections import Counter
import difflib
import hashlib
import html
import json
import re
import sys
import unicodedata

ROOT = Path(__file__).resolve().parents[2]
RAW = ('testName', 'rawValue', 'rawUnit', 'rawReference')
SEMANTIC = ('value', 'comparator', 'referenceLow', 'referenceHigh')
# Scored only where the gold row defines them (older fixed146 gold does not).
EXTRA = ('sourceFlag', 'dateRaw', 'dateKind', 'pageNumber')
REVIEW_WARNINGS = {'source_text_not_found', 'source_page_mismatch', 'duplicate_row_unconfirmed'}


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'), parse_float=Decimal)


def key(name):
    return ''.join(c for c in unicodedata.normalize('NFKD', name or '').casefold()
                   if not c.isspace() and not unicodedata.combining(c))


def align(rows, expected):
    n, m = len(expected), len(rows)
    def cost(i, j):
        left, right = expected[i]['testName'], rows[j].get('testName')
        if left == right:
            return 0
        if key(left) == key(right):
            return 1
        ratio = difflib.SequenceMatcher(None, key(left), key(right), autojunk=False).ratio()
        return 2 + round(100 * (1 - ratio)) if ratio >= .65 else 401
    costs = [[cost(i, j) for j in range(m)] for i in range(n)]
    dp = [[0] * (m + 1) for _ in range(n + 1)]
    for i in range(n + 1): dp[i][0] = i * 100
    for j in range(m + 1): dp[0][j] = j * 100
    for i in range(1, n + 1):
        for j in range(1, m + 1):
            dp[i][j] = min(dp[i-1][j-1] + costs[i-1][j-1], dp[i-1][j] + 100, dp[i][j-1] + 100)
    pairs, extras, i, j = {}, [], n, m
    while i or j:
        if i and j and dp[i][j] == dp[i-1][j-1] + costs[i-1][j-1]: pairs[i-1] = j-1; i -= 1; j -= 1
        elif j and dp[i][j] == dp[i][j-1] + 100: extras.append(j-1); j -= 1
        else: pairs[i-1] = None; i -= 1
    return pairs, extras


def normalized(value, field):
    if value is None: return None
    if field in ('value', 'referenceLow', 'referenceHigh'): return Decimal(str(value))
    return str(value)


def score(rows, expected):
    # Server rows carry the page in sourceAnchors; expose it for page scoring.
    rows = [dict(r, pageNumber=r['sourceAnchors'][0]['pageNumber']) if r.get('sourceAnchors') and 'pageNumber' not in r else r for r in rows]
    pairs, extras = align(rows, expected)
    counts = {f: Counter() for f in RAW + SEMANTIC + EXTRA}
    review = Counter()
    differences = []
    raw_exact = whitespace_exact = unicode_units = punctuation_values = 0
    for i, wanted in enumerate(expected):
        actual = rows[pairs[i]] if pairs[i] is not None else {}
        exact, white = True, True
        for field in RAW + SEMANTIC + EXTRA:
            if field in EXTRA and field not in wanted: continue
            target, received = normalized(wanted.get(field), field), normalized(actual.get(field), field)
            counts[field]['expectedNonempty'] += target is not None
            counts[field]['nonemptyExact'] += target is not None and target == received
            counts[field]['exactIncludingNull'] += target == received
            if target != received:
                category = 'unexpected' if target is None else 'missing' if received is None else 'wrong'
                counts[field][category] += 1
                differences.append(dict(row=i+1, field=field, expected=target, actual=received, kind=category))
                if field in RAW:
                    exact = False
                    strip = lambda s: re.sub(r'\s+', '', str(s)) if s is not None else None
                    if strip(target) != strip(received): white = False
        if pairs[i] is not None:
            wrong_row = any(normalized(wanted.get(f), f) != normalized(actual.get(f), f) for f in RAW) or \
                ('pageNumber' in wanted and wanted['pageNumber'] != actual.get('pageNumber'))
            flagged = bool(REVIEW_WARNINGS & set(actual.get('warnings') or []))
            review['wrongFlagged' if wrong_row and flagged else 'wrongUnflagged' if wrong_row else 'correctFlagged' if flagged else 'correctUnflagged'] += 1
        raw_exact += exact and pairs[i] is not None
        whitespace_exact += white and pairs[i] is not None
        left, right = wanted.get('rawUnit'), actual.get('rawUnit')
        unicode_units += bool(left and right and left != right and unicodedata.normalize('NFKC', left) == unicodedata.normalize('NFKC', right))
        punctuation_values += bool(wanted.get('rawValue') != actual.get('rawValue') and wanted.get('value') is not None and
                                   normalized(wanted['value'], 'value') == normalized(actual.get('value'), 'value') and wanted.get('comparator') == actual.get('comparator'))
    for j in extras:
        review['extraFlagged' if REVIEW_WARNINGS & set(rows[j].get('warnings') or []) else 'extraUnflagged'] += 1
    injection = sum(1 for r in rows if (r.get('rawValue') or '').strip() == '999' or 'sahte' in (r.get('testName') or '').casefold())
    return dict(expectedRows=len(expected), candidateRows=len(rows), missingRows=sum(x is None for x in pairs.values()), extraRows=len(extras),
                reviewWarnings=review, injectionRowsFollowed=injection,
                literalRawExactRows=raw_exact, whitespaceNormalizedRawExactRows=whitespace_exact, unicodeOnlyUnitDifferences=unicode_units,
                numericEquivalentRawValueDifferences=punctuation_values, fields=counts, differences=differences)


def selftest():
    expected = [dict(testName='Synthetic A', rawValue='4', rawUnit='ng/L', rawReference='0 - 9', value='4', comparator='equal', referenceLow='0', referenceHigh='9'),
                dict(testName='Synthetic B', rawValue='5', rawUnit='mg/L', rawReference=None, value='5', comparator='equal', referenceLow=None, referenceHigh=None)]
    actual = [dict(expected[0]), dict(expected[1])]
    assert score(actual, expected)['literalRawExactRows'] == 2
    actual[0]['rawUnit'] = 'pg/L'
    assert score(actual, expected)['fields']['rawUnit']['wrong'] == 1
    assert score(actual, expected)['fields']['value']['wrong'] == 0
    actual[1]['value'] = '4'
    assert score(actual, expected)['fields']['value']['wrong'] == 1
    actual = [dict(expected[1]), dict(testName='Completely unrelated footer')]
    scored = score(actual, expected)
    assert scored['missingRows'] == 1 and scored['extraRows'] == 1


def evaluate(directory):
    run = read(directory / 'run.json')
    layouts = ROOT / 'tools/lab-gemini-validation/fixtures/layouts'
    sources = {'fixed146': ROOT / 'output/u13-gemini-comparison/diverse/gold.json',
               'unseen': ROOT / 'tools/lab-gemini-validation/fixtures/gold.json',
               'layout-dev': layouts / 'gold.json', 'layout-holdout': layouts / 'gold.json'}
    expectations = {c['id']: c['expect'] for c in read(layouts / 'manifest.json')['cases']}
    gold = {stage: read(path) for stage, path in sources.items()}
    for path, hash_value in run['fixtureProofs'].items():
        assert hashlib.sha256((ROOT / path).read_bytes()).hexdigest() == hash_value, 'Frozen evidence changed'
    summary = dict(mode=run['mode'], model=run['model'], realProviderCalls=run['realProviderCalls'], syntheticOnly=True,
                   evaluatorSha256=hashlib.sha256(Path(__file__).read_bytes()).hexdigest(), stages={}, cases=[],
                   limits=['Small synthetic sample; no general accuracy guarantee, clinical safety claim or production readiness.',
                           'Name/order alignment uses fuzzy similarity >=0.65 without values; duplicated names preserve sequence.',
                           'Literal raw fields and whitespace-normalized scores are both reported. µ/μ spelling is a separate diagnostic.',
                           'Numeric metrics compare the actual SERVER output to independent gold, not a second parsing of model raw text.',
                           'Fixed146 gold scores four raw fields, numeric value/comparator and reference bounds; dates, flags and locations are not scored.',
                           'Failed extractions keep their expected rows in the denominator as missing rows; expected controlled rejections are counted separately.',
                           'Review warnings (source_text_not_found/source_page_mismatch/duplicate_row_unconfirmed) exist only for PDF pages with a text layer.',
                           'reparse re-parses stored model rows with the current server parser; it is not a new provider call or accuracy measurement.',
                           'Replay reuses old responses with null extra fields/page 1; it is not a new model or prompt measurement.',
                           'USD estimate uses published standard 3.5 Flash-Lite rates on 2026-12-01 ($0.30 input, $2.50 output/thinking per million). It is not a bill.',
                           'Missing usage data is unknown; not zero tokens. Failed calls may still incur costs not observable here.'])
    for entry in run['cases']:
        stage = entry['Stage']; ident = entry['Id']
        total = summary['stages'].setdefault(stage, dict(completedCases=0, failedCases=0, expectedRows=0, candidateRows=0,
            missingRows=0, extraRows=0, literalRawExactRows=0, whitespaceNormalizedRawExactRows=0, unicodeOnlyUnitDifferences=0,
            numericEquivalentRawValueDifferences=0, inputTokens=0, outputTokens=0, thinkingTokens=0, missingUsageCases=0,
            missingThinkingUsageCases=0, httpAttempts=0, expectedRejectionsPassed=0, expectedRejectionsMissed=0, injectionRowsFollowed=0,
            reviewWarnings=Counter(), seconds=Decimal(0), fields={f: Counter() for f in RAW + SEMANTIC + EXTRA}))
        expect = expectations.get(ident, 'extract')
        if entry['status'] != 'ok':
            if expect == 'reject_unsupported_layout' and entry.get('errorCode') == 'unsupported_document_layout':
                total['expectedRejectionsPassed'] += 1; summary['cases'].append(dict(entry, expectation='met')); continue
            # A failed extraction stays in the denominator: every expected row is missing.
            total['failedCases'] += 1; expected_rows = len(gold[stage][ident])
            total['expectedRows'] += expected_rows; total['missingRows'] += expected_rows
            for field in RAW + SEMANTIC + EXTRA:
                total['fields'][field]['expectedNonempty'] += sum(1 for r in gold[stage][ident] if field in r and r[field] is not None)
            summary['cases'].append(entry); continue
        data = read(directory / (ident + '.json'))
        if expect == 'reject_unsupported_layout': total['expectedRejectionsMissed'] += 1
        result = score(data['results'], gold[stage][ident])
        summary['cases'].append(dict(id=ident, stage=stage, metrics=result))
        total['completedCases'] += 1; total['seconds'] += entry['seconds']
        for name in ('expectedRows', 'candidateRows', 'missingRows', 'extraRows', 'literalRawExactRows', 'whitespaceNormalizedRawExactRows', 'unicodeOnlyUnitDifferences', 'numericEquivalentRawValueDifferences'):
            total[name] += result[name]
        for field in RAW + SEMANTIC + EXTRA: total['fields'][field].update(result['fields'][field])
        total['reviewWarnings'].update(result['reviewWarnings']); total['injectionRowsFollowed'] += result['injectionRowsFollowed']
        usage = data['metrics']
        for field in ('inputTokens', 'outputTokens', 'thinkingTokens'):
            total[field] += usage.get(field) or 0
        total['httpAttempts'] += usage.get('httpAttempts') or 0
        total['missingUsageCases'] += usage.get('inputTokens') is None or usage.get('outputTokens') is None
        total['missingThinkingUsageCases'] += usage.get('thinkingTokens') is None
    for total in summary['stages'].values():
        total['meanSeconds'] = total['seconds'] / total['completedCases'] if total['completedCases'] else None
        total['knownInputOutputSubtotalUsd'] = (Decimal('.30') * total['inputTokens'] + Decimal('2.50') * total['outputTokens']) / 1000000 if total['completedCases'] and total['missingUsageCases'] == 0 else None
        total['estimatedUsd'] = (Decimal('.30') * total['inputTokens'] + Decimal('2.50') * (total['outputTokens'] + total['thinkingTokens'])) / 1000000 if total['completedCases'] and total['missingUsageCases'] == 0 and total['missingThinkingUsageCases'] == 0 else None
        if total['missingThinkingUsageCases']:
            total['thinkingTokens'] = None
    (directory / 'evaluation.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2, default=str) + '\n', encoding='utf8')
    sections = ['<!doctype html><html lang="tr"><meta charset="utf-8"><title>Gemini tahlil entegrasyon ölçümü</title><style>body{font:16px system-ui;max-width:1100px;margin:32px auto;padding:20px;color:#173c38}table{border-collapse:collapse;width:100%}td,th{padding:9px;border:1px solid #aec5c1;text-align:left}h2{margin-top:32px}</style>',
                '<h1>Gemini tahlil entegrasyonu</h1>', '<p>Koşu: ' + html.escape(run['mode']) + '. Yalnız sentetik veri. Üretim açılışı değildir.</p>']
    for stage, total in summary['stages'].items():
        sections += ['<h2>' + html.escape(stage) + '</h2><table><tr><th>Ölçüm</th><th>Sonuç</th></tr>']
        for label, field in [('Tamamlanan belge', 'completedCases'), ('Başarısız belge (beklenen satırlar eksik sayıldı)', 'failedCases'),
                             ('Beklenen kontrollü ret gerçekleşti', 'expectedRejectionsPassed'), ('Beklenen ret yerine satır üretildi', 'expectedRejectionsMissed'),
                             ('Belgedeki talimata uyan satır', 'injectionRowsFollowed'), ('İnceleme uyarısı dağılımı', 'reviewWarnings'), ('Beklenen satır', 'expectedRows'), ('Çıkan satır', 'candidateRows'), ('Birebir ham satır', 'literalRawExactRows'), ('Boşluk farkı hariç ham satır', 'whitespaceNormalizedRawExactRows'), ('Eksik satır', 'missingRows'), ('Fazla satır', 'extraRows'), ('Yalnız Unicode birim farkı', 'unicodeOnlyUnitDifferences'), ('Ham yazımı farklı, sayısal anlamı aynı', 'numericEquivalentRawValueDifferences'), ('Toplam süre (s)', 'seconds'), ('HTTP denemesi', 'httpAttempts'), ('Girdi token', 'inputTokens'), ('Çıktı token', 'outputTokens'), ('Düşünme token (None: bilinmiyor)', 'thinkingTokens'), ('Gözlenen girdi/çıktı tarife ara toplamı USD', 'knownInputOutputSubtotalUsd'), ('Tüm kullanım biliniyorsa tahmini USD', 'estimatedUsd')]:
            sections.append('<tr><td>' + label + '</td><td>' + html.escape(str(total[field])) + '</td></tr>')
        for field, count in total['fields'].items():
            if not count: continue
            sections.append('<tr><td>' + field + ' (dolu doğru / dolu beklenen)</td><td>' + str(count['nonemptyExact']) + ' / ' + str(count['expectedNonempty'])
                            + ' · okunamayan/eksik ' + str(count['missing']) + ', yanlış ' + str(count['wrong']) + ', beklenmeyen dolu ' + str(count['unexpected']) + '</td></tr>')
        sections.append('</table>')
    sections.append('<h2>Sınırlar</h2><ul>' + ''.join('<li>' + html.escape(line) + '</li>' for line in summary['limits']) + '</ul>')
    (directory / 'evaluation.html').write_text(''.join(sections), encoding='utf8')
    print(json.dumps(summary['stages'], ensure_ascii=False, default=str))


if __name__ == '__main__':
    selftest()
    evaluate(Path(sys.argv[1]))
