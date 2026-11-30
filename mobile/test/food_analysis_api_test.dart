import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/auth/login_api.dart';
import 'package:smart_nutrition_mobile/features/auth/refresh_token_store.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_api.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_models.dart';
import 'food_analysis_test_support.dart';

void main() {
  late HttpServer server;
  late AuthSession session;
  late FoodAnalysisApi api;
  late Future<void> Function(HttpRequest) resource;
  int refreshes = 0;
  Future<void> reply(HttpRequest r, int status, Object body) async {
    r.response.statusCode = status;
    r.response.headers.contentType = ContentType.json;
    r.response.write(jsonEncode(body));
    await r.response.close();
  }

  setUp(() async {
    refreshes = 0;
    server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    final refreshExpiry = DateTime.now().toUtc().add(const Duration(days: 10));
    resource = (r) => reply(r, 200, analysisJson());
    server.listen((r) async {
      if (r.uri.path == '/api/v1/auth/login' ||
          r.uri.path == '/api/v1/auth/refresh') {
        await r.drain<void>();
        if (r.uri.path.endsWith('/refresh')) refreshes++;
        await reply(r, 200, {
          'accessToken': 'synthetic.version$refreshes.signature',
          'tokenType': 'Bearer',
          'expiresAt': DateTime.now()
              .toUtc()
              .add(const Duration(minutes: 15))
              .toIso8601String(),
          'refreshToken': (refreshes == 0 ? 'A' : 'B') * 43,
          'refreshTokenExpiresAt': refreshExpiry.toIso8601String(),
        });
      } else if (r.uri.path == '/api/v1/auth/me') {
        await reply(r, 200, {
          'id': '44444444-4444-4444-8444-444444444444',
          'displayName': 'Sentetik',
          'email': 'synthetic@example.test',
          'role': 'client',
          'isEmailVerified': true,
        });
      } else {
        await resource(r);
      }
    });
    session = AuthSession(
      api: LoginApi(baseUri: Uri.parse('http://127.0.0.1:${server.port}')),
      store: _MemoryStore(),
    );
    await session.initialize();
    expect(
      await session.signIn(
        email: 'synthetic@example.test',
        password: 'Synthetic pass',
      ),
      isTrue,
    );
    api = FoodAnalysisApi(session);
  });
  tearDown(() async {
    session.dispose();
    await server.close(force: true);
  });
  test(
    'actual multipart carries one image, UUID, bearer and no JSON macros',
    () async {
      final bytes = Uint8List.fromList([255, 216, 255, 0, 1, 2]);
      final key = newFoodRequestId();
      var calls = 0;
      resource = (r) async {
        calls++;
        expect(r.method, 'POST');
        expect(r.uri.path, '/api/v1/food-analyses');
        expect(r.headers.value('Idempotency-Key'), key);
        expect(r.headers.value('X-Profile-Context'), 'client');
        expect(
          r.headers.value('authorization'),
          startsWith('Bearer synthetic.'),
        );
        expect(r.headers.contentType!.mimeType, 'multipart/form-data');
        final body = await r.fold<List<int>>([], (b, c) => b..addAll(c));
        final text = latin1.decode(body);
        expect('name="image"'.allMatches(text), hasLength(1));
        expect(text, contains('Content-Type: image/jpeg'));
        expect(text, contains('filename="meal.jpg"'));
        expect(text, contains(latin1.decode(bytes)));
        expect(body.length, lessThan(bytes.length + 16384));
        await reply(r, 202, {'id': analysisId, 'status': 'pending'});
      };
      expect(await api.upload(bytes, 'image/jpeg', key), analysisId);
      expect(calls, 1);
    },
  );
  test('POST 401 recovers session but never replays image', () async {
    var calls = 0;
    resource = (r) async {
      calls++;
      await r.drain<void>();
      await reply(r, 401, {});
    };
    await expectLater(
      api.upload(Uint8List.fromList([1]), 'image/jpeg', newFoodRequestId()),
      throwsA(isA<FoodApiException>()),
    );
    expect(calls, 1);
    expect(refreshes, 1);
  });
  test('read 401 recovers once and owner checks remain', () async {
    var calls = 0;
    resource = (r) async {
      calls++;
      await reply(r, calls == 1 ? 401 : 200, calls == 1 ? {} : analysisJson());
    };
    expect((await api.get(analysisId)).id, analysisId);
    expect(calls, 2);
    expect(refreshes, 1);
  });
  test('upload redirects never receive credential or image', () async {
    var calls = 0;
    resource = (r) async {
      calls++;
      await r.drain<void>();
      r.response.statusCode = 307;
      r.response.headers.set('location', '/api/v1/redirect');
      await r.response.close();
    };
    await expectLater(
      api.upload(Uint8List.fromList([1]), 'image/jpeg', newFoodRequestId()),
      throwsA(isA<FoodApiException>()),
    );
    expect(calls, 1);
  });
  for (final status in [400, 409, 413, 415, 422, 429, 503]) {
    test('safe Turkish upload error $status, no provider body', () async {
      resource = (r) async {
        await r.drain<void>();
        await reply(r, status, {
          'requestId': 'safe',
          'error': {
            'code': 'food_analysis_capacity_exceeded',
            'message': 'PRIVATE_PROVIDER_TEXT',
          },
        });
      };
      try {
        await api.upload(
          Uint8List.fromList([1]),
          'image/jpeg',
          newFoodRequestId(),
        );
        fail('Expected failure');
      } on FoodApiException catch (e) {
        expect(e.status, status);
        expect(e.message, isNot(contains('PRIVATE_PROVIDER_TEXT')));
      }
    });
  }
  test(
    'get rejects mismatched analysis ownership reference and extra fields',
    () async {
      final j = analysisJson();
      j['id'] = foodId;
      resource = (r) => reply(r, 200, j);
      await expectLater(api.get(analysisId), throwsA(isA<FoodApiException>()));
      j['id'] = analysisId;
      j['unsafe'] = true;
      await expectLater(api.get(analysisId), throwsA(isA<FoodApiException>()));
    },
  );
  test(
    'full twelve-food result may exceed 64 KiB but remains bounded',
    () async {
      final j = analysisJson();
      j['suggestions'] = List.generate(
        12,
        (index) => {
          ...suggestionJson(name: 'Yemek $index'),
          'uncertainties': List.generate(8, (i) => '$i${'x' * 299}'),
          'visibleComponents': List.generate(
            12,
            (i) => 'Bileşen $i ${'x' * 145}',
          ),
          'alternatives': List.generate(
            3,
            (i) => {
              'displayName': 'Alternatif $i ${'x' * 140}',
              'reason': 'x' * 300,
            },
          ),
        },
      );
      expect(utf8.encode(jsonEncode(j)).length, greaterThan(65536));
      resource = (r) => reply(r, 200, j);
      expect((await api.get(analysisId)).suggestions, hasLength(12));
    },
  );
  test('catalogue search encoding filter pagination and null values', () async {
    resource = (r) async {
      expect(r.uri.queryParameters, {
        'q': 'Çiğ pirinç',
        'page': '2',
        'pageSize': '20',
        'preparation': 'raw',
      });
      await reply(r, 200, {
        'items': [foodJson()],
        'totalCount': 21,
      });
    };
    final page = await api.search('Çiğ pirinç', page: 2, preparation: 'raw');
    expect(page.total, 21);
    expect(page.items.single.nutrients[2], isNull);
    expect(page.items.single.nutrients[3], 0);
  });
  test(
    'meal preview sends only user choices and checks returned item identity',
    () async {
      final items = [
        FoodSelection(
          name: 'Muz',
          grams: 30,
          suggestionIndex: 0,
          food: FoodItem(foodJson()),
        ),
      ];
      resource = (r) async {
        final body = jsonDecode(await utf8.decoder.bind(r).join());
        expect(body, {'items': items.map((i) => i.toJson()).toList()});
        await reply(r, 200, previewJson(items));
      };
      expect((await api.preview(analysisId, items)).partial, isTrue);
      final forged = previewJson(items);
      (forged['items'] as List).first['foodItemId'] = analysisId;
      resource = (r) async {
        await r.drain<void>();
        await reply(r, 200, forged);
      };
      await expectLater(
        api.preview(analysisId, items),
        throwsA(isA<FoodApiException>()),
      );
    },
  );
}

class _MemoryStore implements RefreshTokenStore {
  StoredRefreshToken? value;
  @override
  Future<StoredRefreshToken?> read() async => value;
  @override
  Future<void> write(StoredRefreshToken token) async {
    value = token;
  }

  @override
  Future<void> clear() async {
    value = null;
  }
}
