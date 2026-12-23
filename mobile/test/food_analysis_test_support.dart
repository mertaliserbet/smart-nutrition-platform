import 'dart:async';
import 'dart:typed_data';
import 'dart:convert';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_api.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_models.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_image_picker.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_api.dart';
import 'meal_log_test_support.dart';

const analysisId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const foodId = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
Map<String, Object?> suggestionJson({String name = 'Muz'}) => {
  'displayName': name,
  'confidence': 0.9,
  'quantityGrams': null,
  'portionRangeGrams': null,
  'portionBasis': 'not_estimable',
  'portionEvidence': '',
  'preparation': 'raw',
  'alternatives': <Object?>[],
  'uncertainties': <Object?>[],
  'visibleComponents': <Object?>[],
};
Map<String, Object?> analysisJson({
  String status = 'completed',
  String assessment = 'food',
  String quality = 'usable',
}) => {
  'id': analysisId,
  'status': status,
  'createdAt': '2026-11-30T12:00:00Z',
  'completedAt': status == 'completed' || status == 'failed'
      ? '2026-11-30T12:00:02Z'
      : null,
  'modelVersion': 'gemini-3.5-flash-lite',
  'promptVersion': 'food-recognition-m9-v1',
  'imageAssessment': status == 'completed' ? assessment : null,
  'imageQuality': status == 'completed' ? quality : null,
  'suggestions':
      status == 'completed' && assessment == 'food' && quality == 'usable'
      ? [suggestionJson()]
      : <Object?>[],
  'limitations': status == 'completed'
      ? ['Fotoğraf tartım değildir.']
      : <Object?>[],
  'validationWarnings': <Object?>[],
  'errorCode': status == 'failed' ? 'gemini_timeout' : null,
  'providerStatusCode': null,
  'requiresUserReview': true,
};
Map<String, Object?> foodJson() => {
  'id': foodId,
  'name': 'Muz, olgun',
  'originalName': 'Muz, olgun',
  'aliases': ['muz'],
  'preparation': 'raw',
  'preparationDescription': 'Pişmeden önce',
  'servingBasisGrams': 100,
  'caloriesKcal': 97,
  'proteinGrams': 0.74,
  'carbsGrams': null,
  'fatGrams': 0,
  'dataSource': 'project',
  'sourceFoodId': 'muz',
  'sourceDataType': 'ingredient',
  'sourceVersion': '1',
  'sourceUrl': '',
  'sourceArchiveSha256': 'a' * 64,
  'license': 'Smart Nutrition proje verisi',
  'licenseUrl': '',
  'portions': [
    {
      'sourcePortionId': 'adet',
      'label': '1 muz',
      'sourceAmount': 1,
      'gramWeight': 115,
    },
  ],
  'nutrientMapping': <String, dynamic>{'method': 'direct'},
  'category': 'fresh-fruit',
  'isActive': true,
};
Map<String, Object?> matchesJson({
  String? mealId,
  String status = 'ambiguous',
}) => {
  'foodAnalysisId': analysisId,
  'mealLogId': mealId,
  'matches': [
    {
      'suggestionIndex': 0,
      'displayName': 'Muz',
      'preparation': 'raw',
      'status': status,
      'totalCandidateCount': status == 'unmatched' ? 0 : 1,
      'candidates': status == 'unmatched'
          ? <Object?>[]
          : [
              {
                'foodItem': foodJson(),
                'matchKind': status == 'exact' ? 'alias' : 'terms',
              },
            ],
    },
  ],
};
Map<String, Object?> previewJson(List<FoodSelection> items) => {
  'foodAnalysisId': analysisId,
  'items': items
      .map(
        (i) => {
          'suggestionIndex': i.suggestionIndex,
          'foodItemId': i.food?.id,
          'displayName': i.name.trim(),
          'preparation': i.food?.preparation ?? 'unknown',
          'quantityGrams': i.portion == null ? i.grams : 115,
          'sourcePortionId': i.portion?.id,
          'portionAmount': i.portionAmount,
          'caloriesKcal': null,
          'proteinGrams': null,
          'carbsGrams': null,
          'fatGrams': null,
          'isEstimated': true,
        },
      )
      .toList(),
  'nutrition': {
    'mealLogCount': 0,
    'itemCount': items.length,
    'estimatedItemCount': items.length,
    for (final k in ['caloriesKcal', 'proteinGrams', 'carbsGrams', 'fatGrams'])
      k: {'knownTotal': 0, 'missingItemCount': items.length},
  },
  'isPartial': true,
  'requiresUserConfirmation': true,
};
MealLog aiMeal() => MealLog(
  id: mealId,
  clientId: mealClientId,
  mealType: 'lunch',
  consumedAt: DateTime.utc(2026, 11, 30, 12),
  createdAt: DateTime.utc(2026, 11, 30, 12),
  source: 'ai_assisted',
  foodAnalysisId: analysisId,
  items: sampleMeal().items,
);

class FoodTestApi extends FoodAnalysisApi {
  FoodTestApi(super.session);
  int uploads = 0, reads = 0, matchReads = 0, previews = 0, searches = 0;
  final keys = <String>[], queries = <String>[];

  /// When set, only these queries find the food.
  Set<String>? listed;
  FoodApiException? uploadError, searchError, matchError;
  FoodAnalysis current = FoodAnalysis(analysisJson());
  FoodMatches candidates = FoodMatches(matchesJson());
  Future<FoodAnalysis>? pendingRead;
  Future<FoodPreview>? pendingPreview;
  List<FoodSelection>? lastPreview;
  @override
  Future<String> upload(Uint8List bytes, String mime, String requestId) async {
    uploads++;
    keys.add(requestId);
    if (uploadError != null) throw uploadError!;
    return analysisId;
  }

  @override
  Future<FoodAnalysis> get(String id) async {
    reads++;
    return pendingRead ?? current;
  }

  @override
  Future<FoodMatches> matches(String id) async {
    matchReads++;
    if (matchError != null) throw matchError!;
    return candidates;
  }

  @override
  Future<FoodPreview> preview(String id, List<FoodSelection> items) async {
    previews++;
    lastPreview = items;
    return pendingPreview ?? FoodPreview(previewJson(items));
  }

  @override
  Future<({List<FoodItem> items, int total})> search(
    String q, {
    String? preparation,
    int page = 1,
  }) async {
    searches++;
    queries.add(q);
    if (searchError != null) throw searchError!;
    if (listed?.contains(q) == false) return (items: <FoodItem>[], total: 0);
    return (items: [FoodItem(foodJson())], total: 1);
  }
}

class FoodMealTestApi extends MealTestApi {
  FoodMealTestApi(super.session);
  @override
  Future<MealLog> create(Map<String, Object?> body) async {
    creates++;
    lastBody = body;
    if (failure != null) throw failure!;
    return pendingCreate ?? aiMeal();
  }

  @override
  Future<MealLog> get(String id) async {
    reads++;
    return aiMeal();
  }
}

class FoodTestPicker extends FoodImagePicker {
  FoodImage? next;
  FoodImageException? error;
  final sources = <FoodImageSource>[];
  Future<FoodImage?>? pending;
  @override
  Future<FoodImage?> pick(FoodImageSource source) async {
    sources.add(source);
    if (error != null) throw error!;
    return pending ?? next;
  }

  @override
  Future<FoodImage?> recover() async => null;
}

Future<FoodImage> foodTestImage() async {
  return FoodImage(
    base64Decode(
      'iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAAAmkwkpAAAAEUlEQVR4nGP4cJcBjhiI4wAA/HIc0VX3q0AAAAAASUVORK5CYII=',
    ),
    'image/png',
  );
}
