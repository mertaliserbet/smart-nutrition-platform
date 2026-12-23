import 'dart:math';
import '../../core/network/json_api.dart';

String newFoodRequestId() {
  final b = List.generate(16, (_) => Random.secure().nextInt(256));
  b[6] = (b[6] & 15) | 64;
  b[8] = (b[8] & 63) | 128;
  final h = b.map((v) => v.toRadixString(16).padLeft(2, '0')).join();
  return '${h.substring(0, 8)}-${h.substring(8, 12)}-${h.substring(12, 16)}-${h.substring(16, 20)}-${h.substring(20)}';
}

abstract final class FoodJson {
  static Never invalid() =>
      throw const FormatException('Invalid food response.');
  static Map<String, dynamic> object(
    Object? v,
    List<String> keys, {
    List<String> forbidden = const [],
  }) {
    final object = jsonObjectWithKeys(v, keys, forbidden: forbidden);
    if (object == null) {
      invalid();
    }
    return object;
  }

  static bool uuid(Object? v) =>
      v is String &&
      v != '00000000-0000-0000-0000-000000000000' &&
      RegExp(
        r'^[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}$',
      ).hasMatch(v);
  static String id(Object? v) {
    if (!uuid(v)) invalid();
    return v as String;
  }

  static String text(Object? v, {int max = 2000, bool empty = false}) {
    if (v is! String ||
        (!empty && v.trim().isEmpty) ||
        v.runes.length > max ||
        v.contains('\u0000')) {
      invalid();
    }
    return v;
  }

  static String choice(Object? v, List<String> choices) {
    if (!choices.contains(v)) invalid();
    return v as String;
  }

  static num? number(Object? v, {bool positive = false}) {
    if (v == null) return null;
    if (v is! num || !v.isFinite || v < 0 || positive && v == 0) invalid();
    return v;
  }

  static DateTime instant(Object? v) {
    if (v is! String || !RegExp(r'(Z|[+-]\d{2}:\d{2})$').hasMatch(v)) invalid();
    final r = DateTime.tryParse(v);
    if (r == null) invalid();
    return r.toUtc();
  }

  static List<T> list<T>(
    Object? v,
    T Function(Object?) parse, {
    int min = 0,
    int max = 100,
  }) {
    if (v is! List || v.length < min || v.length > max) invalid();
    return List.unmodifiable(v.map(parse));
  }
}

class FoodSuggestion {
  FoodSuggestion(Object? value) {
    final j = FoodJson.object(
      value,
      [
        'displayName',
        'confidence',
        'quantityGrams',
        'portionRangeGrams',
        'portionBasis',
        'portionEvidence',
        'preparation',
        'alternatives',
        'uncertainties',
        'visibleComponents',
        // Energy and macros come from the catalogue, never from the model.
      ],
      forbidden: const [
        'caloriesKcal',
        'proteinGrams',
        'carbsGrams',
        'fatGrams',
      ],
    );
    name = FoodJson.text(j['displayName'], max: 160);
    confidence = FoodJson.number(j['confidence']);
    if (confidence != null && confidence! > 1 ||
        j['quantityGrams'] != null ||
        j['portionRangeGrams'] != null ||
        j['portionBasis'] != 'not_estimable' ||
        j['portionEvidence'] != '') {
      FoodJson.invalid();
    }
    preparation = FoodJson.choice(j['preparation'], [
      'raw',
      'cooked',
      'mixed',
      'unknown',
    ]);
    alternatives = FoodJson.list(j['alternatives'], (v) {
      final a = FoodJson.object(v, ['displayName', 'reason']);
      return (
        name: FoodJson.text(a['displayName'], max: 160),
        reason: FoodJson.text(a['reason'], max: 300),
      );
    }, max: 3);
    uncertainties = FoodJson.list(
      j['uncertainties'],
      (v) => FoodJson.text(v, max: 300),
      max: 8,
    );
    components = FoodJson.list(
      j['visibleComponents'],
      (v) => FoodJson.text(v, max: 160),
      max: 12,
    );
    if ((confidence == null || confidence! < 0.6) && uncertainties.isEmpty) {
      FoodJson.invalid();
    }
  }
  late final String name, preparation;
  late final num? confidence;
  late final List<({String name, String reason})> alternatives;
  late final List<String> uncertainties, components;
}

class FoodAnalysis {
  FoodAnalysis(Object? value) {
    final j = FoodJson.object(value, [
      'id',
      'status',
      'createdAt',
      'completedAt',
      'modelVersion',
      'promptVersion',
      'imageAssessment',
      'imageQuality',
      'suggestions',
      'limitations',
      'validationWarnings',
      'errorCode',
      'providerStatusCode',
      'requiresUserReview',
    ]);
    id = FoodJson.id(j['id']);
    status = FoodJson.choice(j['status'], [
      'pending',
      'processing',
      'completed',
      'failed',
    ]);
    createdAt = FoodJson.instant(j['createdAt']);
    completedAt = j['completedAt'] == null
        ? null
        : FoodJson.instant(j['completedAt']);
    model = FoodJson.text(j['modelVersion']);
    prompt = FoodJson.text(j['promptVersion']);
    assessment = j['imageAssessment'] == null
        ? null
        : FoodJson.choice(j['imageAssessment'], [
            'food',
            'non_food',
            'uncertain',
          ]);
    quality = j['imageQuality'] == null
        ? null
        : FoodJson.choice(j['imageQuality'], ['usable', 'poor', 'uncertain']);
    suggestions = FoodJson.list(j['suggestions'], FoodSuggestion.new, max: 12);
    limitations = FoodJson.list(
      j['limitations'],
      (v) => FoodJson.text(v, max: 300),
      max: 8,
    );
    warnings = FoodJson.list(
      j['validationWarnings'],
      (v) => FoodJson.text(v, max: 100),
      max: 20,
    );
    errorCode = j['errorCode'] == null
        ? null
        : FoodJson.text(j['errorCode'], max: 100);
    final provider = j['providerStatusCode'];
    if (provider != null &&
        (provider is! int || provider < 400 || provider > 599)) {
      FoodJson.invalid();
    }
    if (j['requiresUserReview'] != true ||
        completedAt != null && completedAt!.isBefore(createdAt)) {
      FoodJson.invalid();
    }
    if (status == 'completed') {
      if (completedAt == null ||
          errorCode != null ||
          provider != null ||
          assessment == null ||
          quality == null ||
          limitations.isEmpty ||
          usable && suggestions.isEmpty ||
          !usable && suggestions.isNotEmpty) {
        FoodJson.invalid();
      }
    } else if (assessment != null ||
        quality != null ||
        suggestions.isNotEmpty ||
        limitations.isNotEmpty ||
        (status == 'failed'
            ? errorCode == null || completedAt == null
            : errorCode != null || completedAt != null || provider != null)) {
      FoodJson.invalid();
    }
  }
  late final String id, status, model, prompt;
  late final String? assessment, quality, errorCode;
  late final DateTime createdAt;
  late final DateTime? completedAt;
  late final List<FoodSuggestion> suggestions;
  late final List<String> limitations, warnings;
  bool get terminal => status == 'completed' || status == 'failed';
  bool get usable => assessment == 'food' && quality == 'usable';
}

const foodPreparationLabels = {
  'raw': 'pişmeden önce',
  'cooked': 'pişmiş',
  'ready': 'hazır',
  'unknown': 'hazırlanışı belirsiz',
};

class FoodPortion {
  FoodPortion(Object? v) {
    final j = FoodJson.object(v, [
      'sourcePortionId',
      'label',
      'sourceAmount',
      'gramWeight',
    ]);
    id = FoodJson.text(j['sourcePortionId']);
    label = FoodJson.text(j['label']);
    amount =
        FoodJson.number(j['sourceAmount'], positive: true) ??
        FoodJson.invalid();
    grams =
        FoodJson.number(j['gramWeight'], positive: true) ?? FoodJson.invalid();
  }
  late final String id, label;
  late final num amount, grams;
}

class FoodItem {
  FoodItem(Object? value) {
    final j = FoodJson.object(value, [
      'id',
      'name',
      'originalName',
      'aliases',
      'preparation',
      'preparationDescription',
      'servingBasisGrams',
      'caloriesKcal',
      'proteinGrams',
      'carbsGrams',
      'fatGrams',
      'dataSource',
      'sourceFoodId',
      'sourceDataType',
      'sourceVersion',
      'sourceUrl',
      'sourceArchiveSha256',
      'license',
      'licenseUrl',
      'portions',
      'nutrientMapping',
      'category',
      'isActive',
    ]);
    id = FoodJson.id(j['id']);
    name = FoodJson.text(j['name']);
    originalName = FoodJson.text(j['originalName']);
    aliases = FoodJson.list(j['aliases'], (v) => FoodJson.text(v), max: 100);
    preparation = FoodJson.choice(j['preparation'], [
      'raw',
      'cooked',
      'ready',
      'unknown',
    ]);
    preparationDescription = FoodJson.text(
      j['preparationDescription'],
      empty: true,
    );
    // Project records are the live catalogue; retired USDA rows only appear on older meals.
    dataSource = FoodJson.choice(j['dataSource'], ['project', 'usda']);
    if (j['servingBasisGrams'] != 100 ||
        j['nutrientMapping'] is! Map<String, dynamic> ||
        j['isActive'] is! bool ||
        j['category'] != null && j['category'] is! String) {
      FoodJson.invalid();
    }
    isActive = j['isActive'] as bool;
    sourceId = FoodJson.text(j['sourceFoodId']);
    version = FoodJson.text(j['sourceVersion']);
    kind = FoodJson.text(j['sourceDataType']);
    FoodJson.text(j['sourceArchiveSha256']);
    for (final k in ['license', 'sourceUrl', 'licenseUrl']) {
      FoodJson.text(j[k], empty: true);
    }
    nutrients = List.unmodifiable(
      [
        'caloriesKcal',
        'proteinGrams',
        'carbsGrams',
        'fatGrams',
      ].map((k) => FoodJson.number(j[k])),
    );
    portions = FoodJson.list(j['portions'], FoodPortion.new, max: 1000);
    if (portions.map((p) => p.id).toSet().length != portions.length) {
      FoodJson.invalid();
    }
  }
  late final String id,
      name,
      originalName,
      preparation,
      preparationDescription,
      dataSource,
      sourceId,
      version,
      kind;
  late final bool isActive;
  late final List<String> aliases;
  String get preparationLabel => foodPreparationLabels[preparation]!;

  /// Where the values come from, as the client sees it.
  String get sourceLabel => dataSource != 'project'
      ? 'Eski katalog kaydı'
      : kind == 'dish'
      ? 'Standart tarif'
      : 'Besin veritabanı';
  late final List<num?> nutrients;
  late final List<FoodPortion> portions;

  /// The household measure offered first, chosen the same way as on the web.
  FoodPortion? get usualPortion =>
      portions.where((p) => p.grams >= 15 && p.grams <= 300).firstOrNull ??
      portions.firstOrNull;
}

class FoodMatch {
  FoodMatch(Object? v) {
    final j = FoodJson.object(v, [
      'suggestionIndex',
      'displayName',
      'preparation',
      'status',
      'totalCandidateCount',
      'candidates',
    ]);
    if (j['suggestionIndex'] is! int ||
        j['suggestionIndex'] < 0 ||
        j['suggestionIndex'] > 11 ||
        j['totalCandidateCount'] is! int ||
        j['totalCandidateCount'] < 0) {
      FoodJson.invalid();
    }
    index = j['suggestionIndex'];
    name = FoodJson.text(j['displayName'], max: 160);
    FoodJson.choice(j['preparation'], ['raw', 'cooked', 'mixed', 'unknown']);
    status = FoodJson.choice(j['status'], ['exact', 'ambiguous', 'unmatched']);
    total = j['totalCandidateCount'];
    candidates = FoodJson.list(j['candidates'], (v) {
      final c = FoodJson.object(v, ['foodItem', 'matchKind']);
      FoodJson.choice(c['matchKind'], [
        'name',
        'alias',
        'alternative',
        'terms',
      ]);
      return FoodItem(c['foodItem']);
    }, max: 20);
    if (candidates.length != min(total, 20) ||
        candidates.map((c) => c.id).toSet().length != candidates.length ||
        status == 'unmatched' && total != 0 ||
        status == 'exact' && total != 1 ||
        status == 'ambiguous' && total == 0) {
      FoodJson.invalid();
    }
  }
  late final int index, total;
  late final String name, status;
  late final List<FoodItem> candidates;
}

class FoodMatches {
  FoodMatches(Object? v) {
    final j = FoodJson.object(v, ['foodAnalysisId', 'mealLogId', 'matches']);
    analysisId = FoodJson.id(j['foodAnalysisId']);
    mealId = j['mealLogId'] == null ? null : FoodJson.id(j['mealLogId']);
    matches = FoodJson.list(j['matches'], FoodMatch.new, max: 12);
    if (matches.indexed.any((v) => v.$1 != v.$2.index)) FoodJson.invalid();
  }
  late final String analysisId;
  late final String? mealId;
  late final List<FoodMatch> matches;
}

/// Quantities originate only from explicit user input or a verified catalogue portion.
class FoodSelection {
  FoodSelection({
    required this.name,
    this.suggestionIndex,
    this.food,
    this.grams,
    this.portion,
    this.portionAmount,
    String? key,
  }) : key = key ?? newFoodRequestId();
  final String key, name;
  final int? suggestionIndex;
  final FoodItem? food;
  final num? grams, portionAmount;
  final FoodPortion? portion;

  /// The same row after the person chose a food and how much of it they ate.
  FoodSelection choose(
    FoodItem food, {
    num? grams,
    FoodPortion? portion,
    num? portionAmount,
  }) => FoodSelection(
    key: key,
    name: food.name,
    suggestionIndex: suggestionIndex,
    food: food,
    grams: grams,
    portion: portion,
    portionAmount: portion == null ? null : portionAmount ?? 1,
  );

  bool get hasAmount => grams != null || portion != null;
  num? get totalGrams => portion == null
      ? grams
      : portion!.grams * portionAmount! / portion!.amount;

  /// Energy, protein, carbohydrate and fat for the chosen amount.
  List<num?> get nutrients {
    final total = totalGrams;
    return [
      for (var i = 0; i < 4; i++)
        food?.nutrients[i] == null || total == null
            ? null
            : food!.nutrients[i]! * total / 100,
    ];
  }

  Map<String, Object?> toJson() => {
    'displayName': name,
    'isEstimated': true,
    'foodItemId': food?.id,
    'quantityGrams': grams,
    'suggestionIndex': suggestionIndex,
    'sourcePortionId': portion?.id,
    'portionAmount': portionAmount,
  };
  bool get valid =>
      name.trim().isNotEmpty &&
      name.runes.length <= 2000 &&
      (grams == null || grams!.isFinite && grams! > 0) &&
      (portionAmount == null ||
          portionAmount!.isFinite && portionAmount! > 0) &&
      (portion == null
          ? portionAmount == null
          : food != null &&
                food!.portions.any((p) => p.id == portion!.id) &&
                portionAmount != null &&
                grams == null);
}

class FoodPreview {
  FoodPreview(Object? v) {
    final j = FoodJson.object(v, [
      'foodAnalysisId',
      'items',
      'nutrition',
      'isPartial',
      'requiresUserConfirmation',
    ]);
    analysisId = FoodJson.id(j['foodAnalysisId']);
    items = FoodJson.list(j['items'], (v) {
      final r = FoodJson.object(v, [
        'suggestionIndex',
        'foodItemId',
        'displayName',
        'preparation',
        'quantityGrams',
        'sourcePortionId',
        'portionAmount',
        'caloriesKcal',
        'proteinGrams',
        'carbsGrams',
        'fatGrams',
        'isEstimated',
      ]);
      if (r['isEstimated'] != true ||
          r['suggestionIndex'] != null &&
              (r['suggestionIndex'] is! int ||
                  r['suggestionIndex'] < 0 ||
                  r['suggestionIndex'] > 11)) {
        FoodJson.invalid();
      }
      if (r['foodItemId'] != null) FoodJson.id(r['foodItemId']);
      FoodJson.text(r['displayName']);
      FoodJson.choice(r['preparation'], ['raw', 'cooked', 'unknown']);
      FoodJson.number(r['quantityGrams'], positive: true);
      FoodJson.number(r['portionAmount'], positive: true);
      if (r['sourcePortionId'] != null) FoodJson.text(r['sourcePortionId']);
      for (final k in [
        'caloriesKcal',
        'proteinGrams',
        'carbsGrams',
        'fatGrams',
      ]) {
        final n = FoodJson.number(r[k]);
        if ((r['foodItemId'] == null || r['quantityGrams'] == null) &&
            n != null) {
          FoodJson.invalid();
        }
      }
      return Map<String, dynamic>.unmodifiable(r);
    }, min: 1);
    final n = FoodJson.object(j['nutrition'], [
      'mealLogCount',
      'itemCount',
      'estimatedItemCount',
      'caloriesKcal',
      'proteinGrams',
      'carbsGrams',
      'fatGrams',
    ]);
    if (n['mealLogCount'] != 0 ||
        n['itemCount'] != items.length ||
        n['estimatedItemCount'] != items.length) {
      FoodJson.invalid();
    }
    totals = List.unmodifiable(
      ['caloriesKcal', 'proteinGrams', 'carbsGrams', 'fatGrams'].map((k) {
        final a = FoodJson.object(n[k], ['knownTotal', 'missingItemCount']);
        final value = FoodJson.number(a['knownTotal']) ?? FoodJson.invalid();
        final missing = a['missingItemCount'];
        if (missing is! int ||
            missing < 0 ||
            missing > items.length ||
            missing != items.where((i) => i[k] == null).length ||
            missing == items.length && value != 0) {
          FoodJson.invalid();
        }
        return (known: value, missing: missing);
      }),
    );
    partial = totals.any((v) => v.missing > 0);
    if (j['isPartial'] != partial || j['requiresUserConfirmation'] != true) {
      FoodJson.invalid();
    }
  }
  late final String analysisId;
  late final List<Map<String, dynamic>> items;
  late final List<({num known, int missing})> totals;
  late final bool partial;
}

String foodValue(num? v, {String unit = 'g'}) =>
    v == null ? 'Bilinmiyor' : '${v.toString().replaceAll('.', ',')} $unit';
