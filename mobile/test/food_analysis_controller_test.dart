import 'dart:async';
import 'dart:typed_data';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_api.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_controller.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_models.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_image_picker.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_api.dart';
import 'food_analysis_test_support.dart';
import 'meal_log_test_support.dart';

void main() {
  test('UUID v4 and independent keys', () {
    final ids = List.generate(50, (_) => newFoodRequestId());
    expect(ids.toSet(), hasLength(50));
    for (final id in ids) {
      expect(
        RegExp(
          r'^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$',
        ).hasMatch(id),
        isTrue,
      );
    }
  });
  for (final state in ['pending', 'processing', 'completed', 'failed']) {
    test('parse $state lifecycle', () {
      expect(FoodAnalysis(analysisJson(status: state)).status, state);
    });
  }
  test('fields added later by the backend are ignored', () {
    final j = analysisJson()..['newField'] = 'synthetic';
    (j['suggestions'] as List).first['newField'] = 1;
    expect(FoodAnalysis(j).suggestions, isNotEmpty);
  });
  for (final scenario in [
    'macro',
    'mass',
    'review',
    'partial_pending',
    'bad_confidence',
    'bad_time',
    'contradiction',
  ]) {
    test('reject unsafe DTO $scenario', () {
      final j = analysisJson();
      switch (scenario) {
        case 'macro':
          (j['suggestions'] as List).first['caloriesKcal'] = 300;
        case 'mass':
          (j['suggestions'] as List).first['quantityGrams'] = 100;
        case 'review':
          j['requiresUserReview'] = false;
        case 'partial_pending':
          j['status'] = 'pending';
        case 'bad_confidence':
          (j['suggestions'] as List).first['confidence'] = 2;
        case 'bad_time':
          j['completedAt'] = '2026-11-29T12:00:00Z';
        case 'contradiction':
          j['imageAssessment'] = 'non_food';
      }
      expect(() => FoodAnalysis(j), throwsFormatException);
    });
  }
  test('nonfood and poor quality can abstain', () {
    expect(FoodAnalysis(analysisJson(assessment: 'non_food')).usable, isFalse);
    expect(FoodAnalysis(analysisJson(quality: 'poor')).suggestions, isEmpty);
  });
  test('catalogue source portions, null and zero survive', () {
    final f = FoodItem(foodJson());
    expect(f.nutrients, [97, 0.74, null, 0]);
    expect(f.portions.single.amount, 1);
    expect(f.portions.single.grams, 115);
    for (final field in ['sourceAmount', 'gramWeight']) {
      final j = foodJson();
      (j['portions'] as List).first[field] = 0;
      expect(() => FoodItem(j), throwsFormatException);
    }
  });
  test(
    'project dishes, ready foods and retired rows show their own source',
    () {
      expect(FoodItem(foodJson()).sourceLabel, 'Besin veritabanı');
      final dish = foodJson()
        ..['sourceDataType'] = 'dish'
        ..['preparation'] = 'ready';
      final parsed = FoodItem(dish);
      expect(
        (parsed.sourceLabel, parsed.preparation),
        ('Standart tarif', 'ready'),
      );
      final retired = foodJson()
        ..['dataSource'] = 'usda'
        ..['category'] = null
        ..['isActive'] = false;
      expect(FoodItem(retired).sourceLabel, 'Eski katalog kaydı');
      expect(FoodItem(retired).isActive, isFalse);
      for (final change in <String, Object?>{
        'dataSource': 'other',
        'isActive': null,
        'category': 3,
        'preparation': 'boiled',
      }.entries) {
        final j = foodJson()..[change.key] = change.value;
        expect(() => FoodItem(j), throwsFormatException, reason: change.key);
      }
    },
  );
  test('preview all-unknown is partial, not a measured zero', () {
    final p = FoodPreview(previewJson([FoodSelection(name: 'Yemek')]));
    expect(p.partial, isTrue);
    expect(p.items.single['caloriesKcal'], isNull);
    expect(p.totals.first, (known: 0, missing: 1));
    final j = previewJson([FoodSelection(name: 'Yemek')]);
    j['isPartial'] = false;
    expect(() => FoodPreview(j), throwsFormatException);
  });
  test('gram and portion choices are exclusive and no macros are sent', () {
    final f = FoodItem(foodJson());
    final p = FoodSelection(
      name: 'Muz',
      food: f,
      portion: f.portions.single,
      portionAmount: 0.5,
    );
    expect(p.valid, isTrue);
    expect(p.toJson()['quantityGrams'], isNull);
    expect(p.toJson().containsKey('caloriesKcal'), isFalse);
    expect(
      FoodSelection(
        name: 'Muz',
        food: f,
        grams: 5,
        portion: f.portions.single,
        portionAmount: 1,
      ).valid,
      isFalse,
    );
    expect(FoodSelection(name: 'Muz', grams: double.nan).valid, isFalse);
  });
  group('controller', () {
    late MealTestSession session;
    late FoodTestApi api;
    late FoodMealTestApi meals;
    late FoodAnalysisController c;
    setUp(() {
      session = MealTestSession();
      api = FoodTestApi(session);
      meals = FoodMealTestApi(session);
      c = FoodAnalysisController(
        api,
        meals,
        pollInterval: const Duration(milliseconds: 5),
        calculateDelay: const Duration(milliseconds: 20),
        maxPolls: 3,
      );
      c.setImage(FoodImage(Uint8List.fromList([1]), 'image/jpeg'));
    });
    tearDown(() {
      c.dispose();
      session.dispose();
    });
    test('requires explicit upload and never selects ambiguous food', () async {
      expect(api.uploads, 0);
      await c.upload();
      expect(api.uploads, 1);
      expect(c.items.single.food, isNull);
      expect(c.items.single.grams, isNull);
      expect(meals.creates, 0);
      expect(c.canConfirm, isFalse);
    });
    test('same key after ambiguous upload; new photo gets new key', () async {
      api.uploadError = const FoodApiException('Bağlantı', uncertain: true);
      await c.upload();
      await c.upload();
      expect(api.keys[0], api.keys[1]);
      c.setImage(FoodImage(Uint8List.fromList([2]), 'image/jpeg'));
      await c.upload();
      expect(api.keys[2], isNot(api.keys[1]));
    });
    test('pending processing completed polling stops', () async {
      api.current = FoodAnalysis(analysisJson(status: 'pending'));
      await c.upload();
      api.current = FoodAnalysis(analysisJson(status: 'processing'));
      await Future<void>.delayed(const Duration(milliseconds: 8));
      api.current = FoodAnalysis(analysisJson());
      await Future<void>.delayed(const Duration(milliseconds: 15));
      expect(c.analysis!.status, 'completed');
      final reads = api.reads;
      await Future<void>.delayed(const Duration(milliseconds: 15));
      expect(api.reads, reads);
    });
    test('hidden page stops polling; resumes once', () async {
      api.current = FoodAnalysis(analysisJson(status: 'pending'));
      await c.upload();
      c.setActive(false);
      final reads = api.reads;
      await Future<void>.delayed(const Duration(milliseconds: 20));
      expect(api.reads, reads);
      api.current = FoodAnalysis(analysisJson());
      c.setActive(true);
      await Future<void>.delayed(const Duration(milliseconds: 2));
      expect(c.analysis!.status, 'completed');
    });
    test('poll budget stops without uploading again', () async {
      api.current = FoodAnalysis(analysisJson(status: 'pending'));
      await c.upload();
      await Future<void>.delayed(const Duration(milliseconds: 40));
      expect(api.reads, 3);
      expect(api.uploads, 1);
      expect(c.error, contains('uzun'));
    });
    test(
      'returning from an editor keeps the completed draft without polling',
      () async {
        await c.upload();
        await c.calculate();
        c.setConfirmed(true);
        final reads = api.reads;
        c.setActive(false);
        c.setActive(true);
        expect(api.reads, reads);
        expect(c.busy, isFalse);
        c.replace(0, FoodSelection(name: 'Düzeltilmiş yemek', grams: 25));
        expect(c.items.single.name, 'Düzeltilmiş yemek');
        expect(c.preview, isNull);
      },
    );
    test('disposal during processing prevents further reads', () async {
      final extra = FoodAnalysisController(
        api,
        meals,
        pollInterval: const Duration(milliseconds: 5),
      );
      extra.setImage(FoodImage(Uint8List.fromList([1]), 'image/jpeg'));
      api.current = FoodAnalysis(analysisJson(status: 'pending'));
      await extra.upload();
      extra.dispose();
      final reads = api.reads;
      await Future<void>.delayed(const Duration(milliseconds: 20));
      expect(api.reads, reads);
    });
    test('edits invalidate preview and confirmation', () async {
      await c.upload();
      await c.calculate();
      c.setConfirmed(true);
      expect(c.canConfirm, isTrue);
      c.replace(0, FoodSelection(name: 'Muz', grams: 50, suggestionIndex: 0));
      expect(c.preview, isNull);
      expect(c.confirmed, isFalse);
      await c.confirm();
      expect(meals.creates, 0);
      await c.calculate();
      c.setConfirmed(true);
      c.setMetadata(text: 'Yeni not');
      expect(c.canConfirm, isFalse);
      expect(c.preview, isNotNull);
    });
    test('values follow every edit without a separate button', () async {
      await c.upload();
      await Future<void>.delayed(c.calculateDelay * 2);
      expect(api.previews, 1);
      expect(c.preview, isNotNull);
      final food = FoodItem(foodJson());
      for (final amount in [1, 1.5, 2]) {
        c.replace(
          0,
          c.items.single.choose(
            food,
            portion: food.portions.single,
            portionAmount: amount,
          ),
        );
      }
      expect(c.preview, isNull);
      await Future<void>.delayed(c.calculateDelay * 2);
      expect(api.previews, 2);
      expect(api.lastPreview!.single.portionAmount, 2);
      expect(meals.creates, 0);
    });
    test('a food picked after failed matches is still calculated', () async {
      api.matchError = const FoodApiException('Bağlantı');
      await c.upload();
      expect(c.error, 'Bağlantı');
      await Future<void>.delayed(c.calculateDelay * 2);
      expect(api.previews, 0);
      final food = FoodItem(foodJson());
      c.replace(0, c.items.single.choose(food, portion: food.portions.single));
      await Future<void>.delayed(c.calculateDelay * 2);
      expect(c.preview, isNotNull);
    });
    test('late preview for older choices is discarded', () async {
      await c.upload();
      final pending = Completer<FoodPreview>();
      api.pendingPreview = pending.future;
      final calculating = c.calculate();
      c.replace(0, FoodSelection(name: 'Başka yemek'));
      pending.complete(FoodPreview(previewJson([FoodSelection(name: 'Muz')])));
      await calculating;
      expect(c.preview, isNull);
    });
    test('explicit confirmation, no double clicks, ai body', () async {
      await c.upload();
      await c.calculate();
      await c.confirm();
      expect(meals.creates, 0);
      c.setConfirmed(true);
      final pending = Completer<MealLog>();
      meals.pendingCreate = pending.future;
      final saving = c.confirm();
      await c.confirm();
      expect(meals.creates, 1);
      expect(meals.lastBody!['source'], 'ai_assisted');
      expect(meals.lastBody!['isConfirmed'], isTrue);
      expect(
        (meals.lastBody!['items'] as List).first.containsKey('caloriesKcal'),
        isFalse,
      );
      pending.complete(aiMeal());
      await saving;
      await c.confirm();
      expect(meals.creates, 1);
      expect(c.saved, isNotNull);
    });
    test(
      'uncertain confirmation checks existing meal without a second POST',
      () async {
        await c.upload();
        await c.calculate();
        c.setConfirmed(true);
        meals.failure = const MealLogApiException('Ağ', uncertain: true);
        await c.confirm();
        expect(c.confirmationUncertain, isTrue);
        await c.confirm();
        expect(meals.creates, 1);
        api.candidates = FoodMatches(matchesJson(mealId: mealId));
        await c.checkConfirmation();
        expect(c.saved!.id, mealId);
        expect(meals.creates, 1);
      },
    );
    test('split replaces whole dish and keeps shared provenance', () async {
      final j = analysisJson();
      (j['suggestions'] as List).first['visibleComponents'] = [
        'Pirinç',
        'Tavuk',
      ];
      api.current = FoodAnalysis(j);
      await c.upload();
      c.split(0);
      expect(c.items.map((i) => i.name), ['Pirinç', 'Tavuk']);
      expect(c.items.map((i) => i.suggestionIndex), [0, 0]);
      expect(c.items.every((i) => i.food == null && i.grams == null), isTrue);
    });
    test('nonfood, poor and failed cannot preview or create meals', () async {
      for (final result in [
        analysisJson(assessment: 'non_food'),
        analysisJson(quality: 'poor'),
        analysisJson(status: 'failed'),
      ]) {
        c.setImage(FoodImage(Uint8List.fromList([1]), 'image/jpeg'));
        api.current = FoodAnalysis(result);
        await c.upload();
        await c.calculate();
        c.setConfirmed(true);
        await c.confirm();
      }
      expect(api.previews, 0);
      expect(meals.creates, 0);
    });
    test(
      'owner changes clear private state and ignore late response',
      () async {
        final pending = Completer<FoodAnalysis>();
        api.pendingRead = pending.future;
        final upload = c.upload();
        await Future<void>.delayed(Duration.zero);
        session.changeOwner();
        pending.complete(FoodAnalysis(analysisJson()));
        await upload;
        expect(c.image, isNull);
        expect(c.items, isEmpty);
        expect(c.analysis, isNull);
        expect(c.authorized, isFalse);
      },
    );
  });
}
