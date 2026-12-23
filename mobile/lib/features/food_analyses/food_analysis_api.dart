import 'dart:async';
import 'dart:io';
import 'dart:typed_data';
import '../../core/network/image_upload.dart';
import '../../core/network/json_api.dart';
import '../auth/auth_session.dart';
import '../auth/login_api.dart';
import 'food_analysis_models.dart';

class FoodApiException implements Exception {
  const FoodApiException(
    this.message, {
    this.status,
    this.code,
    this.uncertain = false,
    this.retryAfter,
  });
  final String message;
  final int? status;
  final String? code;
  final bool uncertain;
  final Duration? retryAfter;
}

String foodFailureMessage(String? code) => switch (code) {
  'gemini_rate_limited' || 'food_analysis_capacity_exceeded' =>
    'Şu an çok fazla fotoğraf inceleniyor. Biraz sonra yeniden dene.',
  'gemini_timeout' =>
    'Fotoğrafı incelemek çok uzun sürdü. Yeniden deneyebilir ya da öğününü kendin yazabilirsin.',
  'gemini_unavailable' || 'gemini_unreachable' || 'gemini_service_error' =>
    'Fotoğraf incelemeye şu an ulaşamıyoruz. Biraz sonra yeniden dene.',
  'gemini_content_blocked' =>
    'Bu fotoğrafı inceleyemedik. Yalnız yemeğin göründüğü başka bir fotoğraf seç.',
  'gemini_request_rejected' =>
    'Fotoğraf şu an incelenemedi. Biraz sonra yeniden dene ya da öğününü kendin yaz.',
  'food_components_overlap' =>
    'Bir yemek ve onun içindeki malzeme birlikte eklenemez. İkisinden birini çıkar.',
  'invalid_food_reference' =>
    'Seçtiğin yemek veya porsiyon artık listemizde yok. Yeniden seç.',
  'food_analysis_not_ready' =>
    'Bu fotoğrafla öğün eklenemiyor. Başka bir yemek fotoğrafı seç.',
  'food_analysis_already_confirmed' =>
    'Bu fotoğrafla daha önce öğün kaydedilmiş.',
  _ =>
    'Bu fotoğraftan emin olamadık. Başka bir fotoğraf dene ya da öğününü kendin yaz.',
};

class FoodAnalysisApi {
  FoodAnalysisApi(this.session);
  final AuthSession session;
  static const root = '/api/v1/food-analyses';
  Future<T> _call<T>(
    Future<JsonApiResponse> Function() send,
    T Function(Object?) parse, {
    int expected = 200,
    bool mutation = false,
  }) async {
    final owner = session.user?.id;
    try {
      final response = await send();
      if (owner == null ||
          !session.isAuthenticated ||
          session.user?.id != owner) {
        throw FoodApiException(
          'Oturumun değişti. Yeniden giriş yap.',
          status: 401,
          uncertain: mutation,
        );
      }
      if (response.statusCode != expected) {
        final code = apiErrorCode(response.body);
        throw FoodApiException(
          switch (response.statusCode) {
            401 => 'Oturumun doğrulanamadı. Yeniden giriş yap.',
            403 => 'Bu işlem için iznin yok.',
            404 => 'Aradığın kayıt bulunamadı.',
            409 =>
              code == 'food_analysis_not_ready'
                  ? foodFailureMessage(code)
                  : 'Bu işlem zaten yapılmış olabilir. Durumu yeniden kontrol et.',
            413 => 'Fotoğraf çok büyük. En fazla 4 MB olabilir.',
            415 => 'Yalnız JPEG veya PNG fotoğraf kullanılabilir.',
            422 =>
              code == null
                  ? 'Bu bilgiler kabul edilmedi. Yemekleri ve miktarları kontrol et.'
                  : foodFailureMessage(code),
            429 =>
              'Şimdilik fotoğraf hakkın doldu ya da önceki fotoğraf hâlâ inceleniyor. Biraz sonra yeniden dene.',
            503 =>
              'Fotoğraf inceleme şu an kapalı. Öğününü kendin yazabilirsin.',
            _ => 'İşlem tamamlanamadı. Biraz sonra yeniden dene.',
          },
          status: response.statusCode,
          code: code,
          retryAfter: response.retryAfter,
          uncertain: mutation && response.statusCode >= 500,
        );
      }
      return parse(response.body);
    } on FoodApiException {
      rethrow;
    } on LoginApiException {
      throw FoodApiException(
        'Oturumun doğrulanamadı. Yeniden giriş yap.',
        status: 401,
        uncertain: mutation,
      );
    } on HandshakeException {
      throw FoodApiException(
        'Güvenli bağlantı kurulamadı.',
        uncertain: mutation,
      );
    } on TimeoutException {
      throw FoodApiException(
        'Yanıt gelmesi çok uzun sürdü. Yeniden dene.',
        uncertain: mutation,
      );
    } on IOException {
      throw FoodApiException(
        'Bağlantı kurulamadı. İnternetini kontrol et.',
        uncertain: mutation,
      );
    } on FormatException {
      throw FoodApiException(
        'Gelen yanıt okunamadı. Biraz sonra yeniden dene.',
        uncertain: mutation,
      );
    }
  }

  Future<String> upload(Uint8List bytes, String mime, String requestId) =>
      _call(
        () => session.authorizedImageUpload(
          ApiImageUpload(bytes, mime, requestId),
        ),
        (v) {
          final j = FoodJson.object(v, ['id', 'status']);
          FoodJson.choice(j['status'], [
            'pending',
            'processing',
            'completed',
            'failed',
          ]);
          return FoodJson.id(j['id']);
        },
        expected: 202,
        mutation: true,
      );
  Future<FoodAnalysis> get(String id) {
    FoodJson.id(id);
    return _call(
      () => session.authorizedRequest(
        path: '$root/$id',
        profileContext: 'client',
        maxResponseBytes: 256 * 1024,
      ),
      (v) {
        final r = FoodAnalysis(v);
        if (r.id != id) FoodJson.invalid();
        return r;
      },
    );
  }

  Future<FoodMatches> matches(String id) {
    FoodJson.id(id);
    return _call(
      () => session.authorizedRequest(
        path: '$root/$id/matches',
        profileContext: 'client',
        maxResponseBytes: 4 * 1024 * 1024,
      ),
      (v) {
        final r = FoodMatches(v);
        if (r.analysisId != id) FoodJson.invalid();
        return r;
      },
    );
  }

  Future<FoodPreview> preview(String id, List<FoodSelection> items) {
    FoodJson.id(id);
    return _call(
      () => session.authorizedRequest(
        path: '$root/$id/meal-preview',
        method: 'POST',
        payload: {'items': items.map((v) => v.toJson()).toList()},
        profileContext: 'client',
        maxResponseBytes: 1024 * 1024,
      ),
      (v) {
        final p = FoodPreview(v);
        if (p.analysisId != id || p.items.length != items.length) {
          FoodJson.invalid();
        }
        for (var i = 0; i < items.length; i++) {
          final input = items[i];
          final row = p.items[i];
          if (row['foodItemId'] != input.food?.id ||
              row['displayName'] != input.name.trim() ||
              row['suggestionIndex'] != input.suggestionIndex ||
              row['sourcePortionId'] != input.portion?.id ||
              row['portionAmount'] != input.portionAmount ||
              input.portion == null && row['quantityGrams'] != input.grams) {
            FoodJson.invalid();
          }
        }
        return p;
      },
    );
  }

  Future<({List<FoodItem> items, int total})> search(
    String query, {
    String? preparation,
    int page = 1,
  }) {
    if (query.trim().isEmpty ||
        query.runes.length > 200 ||
        page < 1 ||
        preparation != null &&
            !['raw', 'cooked', 'unknown'].contains(preparation)) {
      FoodJson.invalid();
    }
    final path = Uri(
      path: '/api/v1/food-items',
      queryParameters: {
        'q': query.trim(),
        'page': '$page',
        'pageSize': '20',
        'preparation': ?preparation,
      },
    ).toString();
    return _call(
      () => session.authorizedRequest(
        path: path,
        profileContext: 'client',
        maxResponseBytes: 4 * 1024 * 1024,
      ),
      (v) {
        final j = FoodJson.object(v, ['items', 'totalCount']);
        if (j['totalCount'] is! int || j['totalCount'] < 0) FoodJson.invalid();
        final items = FoodJson.list(j['items'], FoodItem.new, max: 20);
        if (items.length > j['totalCount'] ||
            items.map((v) => v.id).toSet().length != items.length) {
          FoodJson.invalid();
        }
        return (items: items, total: j['totalCount'] as int);
      },
    );
  }
}
