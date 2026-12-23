import 'dart:async';
import 'package:flutter/foundation.dart';
import '../auth/auth_session.dart';
import '../nutrition/meal_log_api.dart';
import 'food_analysis_api.dart';
import 'food_analysis_models.dart';
import 'food_image_picker.dart';

class FoodAnalysisController extends ChangeNotifier {
  FoodAnalysisController(
    this.api,
    this.meals, {
    this.pollInterval = const Duration(milliseconds: 1500),
    this.maxPolls = 60,
    this.calculateDelay = const Duration(milliseconds: 350),
  }) : session = api.session,
       owner = api.session.user?.id,
       _continuity = api.session.accountContinuity {
    session.addListener(_sessionChanged);
  }
  final FoodAnalysisApi api;
  final MealLogApi meals;
  final AuthSession session;
  final String? owner;
  final Object? _continuity;
  final Duration pollInterval, calculateDelay;
  final int maxPolls;
  FoodImage? image;
  String? requestId, analysisId, error;
  FoodAnalysis? analysis;
  FoodMatches? matches;
  FoodPreview? preview;
  MealLog? saved;
  List<FoodSelection> _items = [];
  List<FoodSelection> get items => List.unmodifiable(_items);
  bool busy = false,
      confirmed = false,
      confirmationUncertain = false,
      saving = false,
      calculating = false;
  bool _disposed = false, _active = true, _ownerChanged = false;
  bool _authenticationPaused = false, _resumePending = false;
  bool get authenticationPaused => _authenticationPaused && !_ownerChanged;
  int _generation = 0, _draft = 0, _polls = 0;
  Timer? _timer, _calculation;
  String mealType = mealTypeAt(DateTime.now()), note = '';
  DateTime consumedAt = DateTime.now();
  bool get authorized =>
      !_ownerChanged &&
      owner != null &&
      session.isAuthenticated &&
      session.user?.id == owner;
  bool get usable => analysis?.status == 'completed' && analysis!.usable;
  bool get canEdit =>
      authorized && !busy && !confirmationUncertain && saved == null;
  bool get canConfirm =>
      canEdit &&
      _active &&
      usable &&
      preview != null &&
      confirmed &&
      _items.isNotEmpty &&
      _items.every((v) => v.valid);
  bool _current(int generation) =>
      !_disposed && authorized && generation == _generation;
  bool get _sameVerifiedSession =>
      _continuity != null && identical(_continuity, session.accountContinuity);
  bool _belongs(int generation) =>
      !_disposed &&
      !_ownerChanged &&
      generation == _generation &&
      (_sameVerifiedSession || authorized);
  void _emit() {
    _planCalculation();
    if (!_disposed) notifyListeners();
  }

  /// Keeps the server's values up to date without a separate button. A failed
  /// calculation waits for an edit or an explicit retry.
  void _planCalculation() {
    if (_disposed ||
        !_active ||
        !canEdit ||
        !usable ||
        preview != null ||
        calculating ||
        error != null ||
        _items.isEmpty ||
        !_items.every((v) => v.valid)) {
      _calculation?.cancel();
      _calculation = null;
      return;
    }
    _calculation ??= Timer(calculateDelay, () => unawaited(calculate()));
  }

  void _sessionChanged() {
    if (!authorized) {
      if (!_ownerChanged && _sameVerifiedSession) {
        if (!_authenticationPaused) _invalidate();
        _authenticationPaused = true;
        _timer?.cancel();
        _emit();
        return;
      }
      _ownerChanged = true;
      ++_generation;
      _timer?.cancel();
      image = null;
      analysis = null;
      matches = null;
      preview = null;
      saved = null;
      _items = [];
      note = '';
      confirmed = false;
      requestId = null;
      analysisId = null;
      confirmationUncertain = false;
      error = 'Oturumun değişti. Yeniden giriş yap.';
      _emit();
    } else if (_authenticationPaused) {
      _authenticationPaused = false;
      _resumePending = true;
      _resumeAfterAuthentication();
      _emit();
    }
  }

  void _resumeAfterAuthentication() {
    if (!_resumePending || !_active || !authorized || busy || saved != null) {
      return;
    }
    _resumePending = false;
    if (confirmationUncertain) {
      unawaited(checkConfirmation());
    } else if (analysisId != null) {
      unawaited(refresh());
    }
  }

  void setActive(bool active) {
    if (_disposed || _active == active) return;
    _active = active;
    _timer?.cancel();
    if (active) _resumeAfterAuthentication();
    _planCalculation();
    if (active &&
        authorized &&
        !busy &&
        analysisId != null &&
        saved == null &&
        analysis?.terminal != true) {
      unawaited(refresh());
    }
  }

  void setImage(FoodImage value) {
    if (!canEdit) return;
    ++_generation;
    _timer?.cancel();
    image = value;
    requestId = newFoodRequestId();
    analysisId = null;
    analysis = null;
    matches = null;
    _items = [];
    preview = null;
    confirmed = false;
    error = null;
    _polls = 0;
    _emit();
  }

  Future<void> upload() async {
    if (!canEdit || !_active || image == null || analysisId != null) return;
    final g = _generation;
    busy = true;
    error = null;
    _emit();
    try {
      final id = await api.upload(image!.bytes, image!.mimeType, requestId!);
      if (_current(g)) analysisId = id;
    } catch (e) {
      if (_belongs(g)) error = _message(e);
    } finally {
      if (_belongs(g)) {
        busy = false;
        _emit();
        _resumeAfterAuthentication();
      }
    }
    if (_current(g) && _active && analysisId != null) await refresh();
  }

  void _schedule() {
    _timer?.cancel();
    if (_disposed ||
        !_active ||
        !authorized ||
        analysis?.terminal == true ||
        saved != null) {
      return;
    }
    if (_polls >= maxPolls) {
      error =
          'Bu iş beklediğimizden uzun sürdü. Birazdan yeniden bakabilirsin.';
      _emit();
      return;
    }
    _timer = Timer(pollInterval, () => unawaited(refresh()));
  }

  Future<void> refresh() async {
    if (_disposed ||
        !authorized ||
        !_active ||
        busy ||
        analysisId == null ||
        saved != null) {
      return;
    }
    final g = _generation;
    busy = true;
    error = null;
    ++_polls;
    _emit();
    try {
      final a = await api.get(analysisId!);
      if (!_current(g)) return;
      final initialize = analysis?.status != 'completed';
      analysis = a;
      if (a.status == 'failed') error = foodFailureMessage(a.errorCode);
      if (a.status == 'completed' && a.usable) {
        if (initialize) {
          _items = a.suggestions.indexed
              .map((s) => FoodSelection(name: s.$2.name, suggestionIndex: s.$1))
              .toList();
          _invalidate();
        }
        if (_active && matches == null) {
          final m = await api.matches(a.id);
          if (!_current(g)) return;
          if (m.matches.length != a.suggestions.length ||
              m.matches.indexed.any(
                (v) => v.$2.name != a.suggestions[v.$1].name,
              )) {
            FoodJson.invalid();
          }
          matches = m;
          if (m.mealId != null) {
            confirmationUncertain = true;
            error =
                'Bu fotoğrafla daha önce öğün kaydedilmiş. Kaydı kontrol et.';
          }
        }
      }
    } catch (e) {
      if (_belongs(g)) error = _message(e);
    } finally {
      if (_belongs(g)) {
        busy = false;
        _emit();
        _resumeAfterAuthentication();
      }
    }
    if (_current(g) && error == null) _schedule();
  }

  void _invalidate() {
    ++_draft;
    _calculation?.cancel();
    _calculation = null;
    preview = null;
    confirmed = false;
  }

  void setMetadata({String? type, DateTime? time, String? text}) {
    if (!canEdit) return;
    if (type != null) mealType = type;
    if (time != null) consumedAt = time;
    if (text != null) note = text;
    // The values do not depend on these, but they were not confirmed yet.
    confirmed = false;
    _emit();
  }

  void replace(int index, FoodSelection value) {
    if (!canEdit || index < 0 || index >= _items.length) return;
    _items[index] = value;
    _invalidate();
    error = null;
    _emit();
  }

  void add(FoodSelection value) {
    if (!canEdit || !usable || _items.length >= 100) return;
    _items.add(value);
    _invalidate();
    error = null;
    _emit();
  }

  void remove(int index) {
    if (!canEdit || index < 0 || index >= _items.length) return;
    _items.removeAt(index);
    _invalidate();
    error = null;
    _emit();
  }

  void split(int index) {
    if (!canEdit || index < 0 || index >= _items.length) return;
    final item = _items[index], source = _items[index].suggestionIndex;
    final components = source == null
        ? <String>[]
        : analysis!.suggestions[source].components;
    final names = components.isEmpty ? ['', ''] : components;
    if (_items.length - 1 + names.length > 100) return;
    _items.removeAt(index);
    _items.insertAll(
      index,
      names.map(
        (name) =>
            FoodSelection(name: name, suggestionIndex: item.suggestionIndex),
      ),
    );
    _invalidate();
    error = null;
    _emit();
  }

  void setConfirmed(bool value) {
    if (!canEdit || preview == null) return;
    confirmed = value;
    _emit();
  }

  Future<void> calculate() async {
    _calculation?.cancel();
    _calculation = null;
    if (!canEdit ||
        calculating ||
        !_active ||
        !usable ||
        _items.isEmpty ||
        !_items.every((v) => v.valid)) {
      return;
    }
    final g = _generation, d = _draft;
    final choices = List<FoodSelection>.of(_items);
    preview = null;
    confirmed = false;
    calculating = true;
    error = null;
    _emit();
    try {
      final p = await api.preview(analysisId!, choices);
      if (_current(g) && d == _draft) preview = p;
    } catch (e) {
      if (_current(g) && d == _draft) error = _message(e);
    } finally {
      calculating = false;
      if (_belongs(g)) _emit();
    }
  }

  Future<void> confirm() async {
    if (!canConfirm) return;
    final g = _generation;
    saving = true;
    busy = true;
    confirmationUncertain = true;
    error = null;
    _emit();
    try {
      final meal = await meals.create({
        'mealType': mealType,
        'consumedAt': consumedAt.toUtc().toIso8601String(),
        'note': note.trim().isEmpty ? null : note,
        'source': 'ai_assisted',
        'foodAnalysisId': analysisId,
        'isConfirmed': true,
        'items': _items.map((v) => v.toJson()).toList(),
      });
      if (_current(g)) {
        if (meal.source != 'ai_assisted' || meal.foodAnalysisId != analysisId) {
          throw const MealLogApiException.invalid(uncertain: true);
        }
        saved = meal;
        confirmationUncertain = false;
      }
    } catch (e) {
      if (_belongs(g)) {
        confirmationUncertain =
            !authorized ||
            e is MealLogApiException && (e.uncertain || e.statusCode == 409);
        error = confirmationUncertain
            ? 'Öğünün kaydedildi mi, emin olamadık. Yeniden kaydetmeden önce kontrol et.'
            : _message(e);
      }
    } finally {
      saving = false;
      if (_belongs(g)) {
        busy = false;
        _emit();
        _resumeAfterAuthentication();
      }
    }
  }

  Future<void> checkConfirmation() async {
    if (!authorized ||
        !_active ||
        busy ||
        !confirmationUncertain ||
        analysisId == null) {
      return;
    }
    final g = _generation;
    busy = true;
    _emit();
    try {
      final m = await api.matches(analysisId!);
      if (!_current(g)) return;
      if (m.mealId == null) {
        error =
            'Kayıt henüz görünmüyor. Biraz sonra yeniden kontrol et ya da öğün geçmişine bak.';
      } else {
        final meal = await meals.get(m.mealId!);
        if (_current(g)) {
          if (meal.source != 'ai_assisted' ||
              meal.foodAnalysisId != analysisId) {
            FoodJson.invalid();
          }
          saved = meal;
          error = null;
        }
      }
    } catch (e) {
      if (_belongs(g)) error = _message(e);
    } finally {
      if (_belongs(g)) {
        busy = false;
        _emit();
        _resumeAfterAuthentication();
      }
    }
  }

  String _message(Object e) => e is FoodApiException
      ? e.message
      : e is MealLogApiException
      ? e.message
      : 'İşlem tamamlanamadı. Bağlantını kontrol edip yeniden dene.';
  @override
  void dispose() {
    _disposed = true;
    ++_generation;
    _timer?.cancel();
    _calculation?.cancel();
    session.removeListener(_sessionChanged);
    image = null;
    _items = [];
    super.dispose();
  }
}
