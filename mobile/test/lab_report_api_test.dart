import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/network/document_upload.dart';
import 'package:smart_nutrition_mobile/core/network/document_download.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/auth/login_api.dart';
import 'package:smart_nutrition_mobile/features/auth/refresh_token_store.dart';
import 'package:smart_nutrition_mobile/features/dietitians/dietitian_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_models.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_api.dart';
import 'lab_report_test_support.dart';

void main() {
  late HttpServer server;
  late AuthSession session;
  late LabReportsApi api;
  late DietitianApi d;
  late Future<void> Function(HttpRequest) resource;
  var refreshes = 0;
  var resourceCalls = 0;
  Future<void> reply(HttpRequest r, int status, Object? value) async {
    r.response.statusCode = status;
    r.response.headers.contentType = ContentType.json;
    if (value != null) r.response.write(jsonEncode(value));
    await r.response.close();
  }

  setUp(() async {
    refreshes = 0;
    resourceCalls = 0;
    server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    final expiry = DateTime.now().toUtc().add(const Duration(days: 10));
    resource = (r) => reply(r, 200, labSummary());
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
          'refreshTokenExpiresAt': expiry.toIso8601String(),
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
        resourceCalls++;
        await resource(r);
      }
    });
    session = AuthSession(
      api: LoginApi(baseUri: Uri.parse('http://127.0.0.1:${server.port}')),
      store: _Store(),
    );
    await session.initialize();
    expect(
      await session.signIn(
        email: 'synthetic@example.test',
        password: 'Synthetic pass',
      ),
      isTrue,
    );
    api = LabReportsApi(session);
    d = DietitianApi(session);
  });
  tearDown(() async {
    session.dispose();
    await server.close(force: true);
  });
  test('disabled capabilities are read from the authenticated API', () async {
    resource = (r) async {
      expect(r.uri.toString(), '/api/v1/consent-records/policy');
      expect(r.headers.value('X-Profile-Context'), 'client');
      await reply(r, 200, labCapabilities(enabled: false));
    };
    final result = await api.capabilities();
    expect(result.policy, isNull);
    expect(result.canUpload, isFalse);
    expect(result.canCreateConsent, isFalse);
    expect(result.canShare, isFalse);
    expect(resourceCalls, 1);
  });
  test(
    'history uses canonical paginated metadata and strict summaries',
    () async {
      resource = (r) async {
        expect(r.method, 'GET');
        expect(r.uri.toString(), '/api/v1/lab-reports?page=2&pageSize=10');
        expect(r.headers.value('X-Profile-Context'), 'client');
        await reply(r, 200, {
          'items': [labSummary()],
          'totalCount': 11,
        });
      };
      final result = await api.list(page: 2);
      expect(result.totalCount, 11);
      expect(result.items.single.id, labId);
      for (final body in [
        {
          'items': [labSummary(), labSummary()],
          'totalCount': 2,
        },
        {
          'items': [labSummary()],
          'totalCount': 0,
        },
        {
          'items': [
            {...labSummary(), 'results': []},
          ],
          'totalCount': 1,
        },
      ]) {
        resource = (r) => reply(r, 200, body);
        await expectLater(api.list(), throwsA(isA<LabApiException>()));
      }
    },
  );
  test('DELETE has no body and is never replayed after 401', () async {
    resource = (r) async {
      expect(r.method, 'DELETE');
      expect(r.uri.path, '/api/v1/lab-reports/$labId');
      expect(await r.fold<int>(0, (size, bytes) => size + bytes.length), 0);
      await reply(r, 204, null);
    };
    await api.delete(labId);
    resourceCalls = 0;
    resource = (r) async {
      await r.drain<void>();
      await reply(r, 401, {});
    };
    await expectLater(api.delete(labId), throwsA(isA<LabApiException>()));
    expect(resourceCalls, 1);
    expect(refreshes, 1);
  });
  test(
    'original bytes use authenticated GET, no Range, no cookies and no URL handoff',
    () async {
      resource = (r) async {
        expect(r.method, 'GET');
        expect(r.uri.path, '/api/v1/lab-reports/$labId/document');
        expect(
          r.headers.value('authorization'),
          startsWith('Bearer synthetic.'),
        );
        expect(r.headers.value('X-Profile-Context'), 'client');
        expect(r.headers.value('range'), isNull);
        expect(r.headers.value('cookie'), isNull);
        r.response.headers.contentType = ContentType('image', 'png');
        r.response.headers.set('Cache-Control', 'no-store');
        r.response.headers.set('X-Content-Type-Options', 'nosniff');
        r.response.contentLength = labPng().length;
        r.response.add(labPng());
        await r.response.close();
      };
      final result = await api.download(
        ApiDocumentDownload(labId, 'image/png', labPng().length),
      );
      expect(result.bytes, labPng());
      expect(() => result.bytes[0] = 0, throwsUnsupportedError);
      expect(resourceCalls, 1);
    },
  );
  for (final invalid in [
    'mime',
    'size',
    'cache',
    'nosniff',
    'redirect',
    'partial',
  ]) {
    test('document download rejects $invalid', () async {
      resource = (r) async {
        r.response.statusCode = invalid == 'redirect'
            ? 307
            : invalid == 'partial'
            ? 206
            : 200;
        r.response.headers.contentType = ContentType(
          'image',
          invalid == 'mime' ? 'jpeg' : 'png',
        );
        r.response.headers.set(
          'Cache-Control',
          invalid == 'cache' ? 'public' : 'no-store',
        );
        r.response.headers.set(
          'X-Content-Type-Options',
          invalid == 'nosniff' ? 'invalid' : 'nosniff',
        );
        r.response.headers.set('location', '/must-not-follow');
        r.response.contentLength = labPng().length;
        r.response.add(labPng());
        await r.response.close();
      };
      await expectLater(
        api.download(
          ApiDocumentDownload(
            labId,
            'image/png',
            labPng().length + (invalid == 'size' ? 1 : 0),
          ),
        ),
        throwsA(isA<LabApiException>()),
      );
      expect(resourceCalls, 1);
    });
  }
  test(
    'document GET may recover auth once; cancelled transport never sends',
    () async {
      resource = (r) async {
        if (resourceCalls == 1) {
          await reply(r, 401, {});
          return;
        }
        r.response.headers.contentType = ContentType('image', 'png');
        r.response.headers.set('Cache-Control', 'no-store');
        r.response.headers.set('X-Content-Type-Options', 'nosniff');
        r.response.contentLength = labPng().length;
        r.response.add(labPng());
        await r.response.close();
      };
      await api.download(
        ApiDocumentDownload(labId, 'image/png', labPng().length),
      );
      expect(resourceCalls, 2);
      expect(refreshes, 1);
      final cancelled = ApiDocumentDownload(labId, 'image/png', labPng().length)
        ..cancel();
      await expectLater(
        api.download(cancelled),
        throwsA(isA<LabApiException>()),
      );
      expect(resourceCalls, 2);
    },
  );
  test(
    'one multipart document, original bytes, metadata, progress, no invented idempotency header',
    () async {
      final bytes = Uint8List.fromList('%PDF-1.4 synthetic'.codeUnits);
      final progress = <double>[];
      resource = (r) async {
        expect(r.method, 'POST');
        expect(r.uri.path, '/api/v1/lab-reports');
        expect(
          r.headers.value('authorization'),
          startsWith('Bearer synthetic.'),
        );
        expect(r.headers.value('X-Profile-Context'), 'client');
        expect(r.headers.value('Idempotency-Key'), isNull);
        final raw = await r.fold<List<int>>([], (b, c) => b..addAll(c));
        final body = latin1.decode(raw);
        expect('name="document"'.allMatches(body), hasLength(1));
        expect(body, contains('filename="tahlil-belgesi.pdf"'));
        expect(body, contains('name="labName"'));
        expect(body, contains('name="collectedDate"'));
        expect(body, contains(latin1.decode(bytes)));
        expect(body, isNot(contains('name="image"')));
        await reply(r, 201, labSummary(size: bytes.length));
      };
      final result = await api.upload(
        ApiDocumentUpload(
          bytes,
          'application/pdf',
          labName: 'Sentetik',
          collectedDate: '2026-11-30',
          onProgress: progress.add,
        ),
      );
      expect(result.document!.status, 'quarantined');
      expect(progress.first, 0);
      expect(progress.last, 1);
      expect(resourceCalls, 1);
    },
  );
  test(
    'stored image size may differ after re-encoding; a PDF size may not',
    () async {
      resource = (r) async {
        await r.drain<void>();
        await reply(r, 201, labSummary(mime: 'image/png', size: 20520));
      };
      final image = await api.upload(
        ApiDocumentUpload(Uint8List(18312), 'image/png'),
      );
      expect(image.document!.size, 20520);
      resource = (r) async {
        await r.drain<void>();
        await reply(r, 201, labSummary(size: 20520));
      };
      await expectLater(
        api.upload(ApiDocumentUpload(Uint8List(18312), 'application/pdf')),
        throwsA(isA<LabApiException>()),
      );
    },
  );
  test('upload 401 recovers auth but never replays bytes', () async {
    resource = (r) async {
      await r.drain<void>();
      await reply(r, 401, {});
    };
    await expectLater(
      api.upload(ApiDocumentUpload(Uint8List.fromList([1]), 'image/png')),
      throwsA(isA<LabApiException>()),
    );
    expect(resourceCalls, 1);
    expect(refreshes, 1);
    expect(session.isAuthenticated, isTrue);
  });
  for (final status in [400, 403, 409, 413, 415, 422, 429, 500]) {
    test('safe upload error $status', () async {
      resource = (r) async {
        await r.drain<void>();
        await reply(r, status, {
          'requestId': 'safe',
          'error': {'code': 'error', 'message': 'PRIVATE_DOCUMENT_TEXT'},
        });
      };
      try {
        await api.upload(
          ApiDocumentUpload(Uint8List.fromList([1]), 'image/png'),
        );
        fail('Expected failure');
      } on LabApiException catch (e) {
        expect(e.status, status);
        expect(e.message, isNot(contains('PRIVATE_DOCUMENT_TEXT')));
        expect(e.uncertain, status >= 500);
      }
      expect(resourceCalls, 1);
    });
  }
  test('upload image quality rejection explains the retry path', () async {
    resource = (r) async {
      await r.drain<void>();
      await reply(r, 422, {
        'requestId': 'safe',
        'error': {
          'code': 'lab_image_quality_too_low',
          'message': 'PRIVATE_DOCUMENT_TEXT',
        },
      });
    };
    try {
      await api.upload(ApiDocumentUpload(Uint8List.fromList([1]), 'image/png'));
      fail('Expected failure');
    } on LabApiException catch (e) {
      expect(e.status, 422);
      expect(e.uncertain, isFalse);
      expect(e.message, contains('net'));
      expect(e.message, contains('PDF'));
      expect(e.message, isNot(contains('PRIVATE_DOCUMENT_TEXT')));
    }
    expect(resourceCalls, 1);
  });
  test('document redirects are not followed', () async {
    resource = (r) async {
      await r.drain<void>();
      r.response.statusCode = 307;
      r.response.headers.set('location', '/api/v1/other');
      await r.response.close();
    };
    await expectLater(
      api.upload(ApiDocumentUpload(Uint8List.fromList([1]), 'image/png')),
      throwsA(isA<LabApiException>()),
    );
    expect(resourceCalls, 1);
  });
  test('six-category list keeps old fields and lab consent', () async {
    resource = (r) async => reply(r, 200, {
      'totalCount': 6,
      'items': [
        for (var i = 0; i < 5; i++)
          {
            ...labPermission(granted: false, consentId: null),
            'id': '00000000-0000-4000-8000-00000000000$i',
            'category': DietitianApi.sharingCategories[i],
          },
        labPermission(granted: true),
      ],
    });
    final rows = await d.permissions(labRelationId);
    expect(rows, hasLength(6));
    expect(rows.last.consentRecordId, labConsentId);
  });
  test(
    'metadata route never downloads results or insight; bad identity rejected',
    () async {
      resource = (r) async {
        expect(r.uri.path, '/api/v1/lab-reports/$labId');
        await reply(r, 200, {...labSummary(), 'id': labDocId});
      };
      await expectLater(api.get(labId), throwsA(isA<LabApiException>()));
    },
  );
  test('sharing uses relationship query then explicit boolean PATCH', () async {
    resource = (r) async {
      expect(r.uri.path, '/api/v1/lab-reports/$labId/sharing');
      if (r.method == 'GET') {
        expect(r.uri.queryParameters, {'relationshipId': labRelationId});
        await reply(r, 200, labShare());
      } else {
        expect(jsonDecode(await utf8.decoder.bind(r).join()), {
          'relationshipId': labRelationId,
          'isGranted': false,
        });
        await reply(r, 200, labShare(granted: false));
      }
    };
    // No stored row: included in the relationship-wide consent.
    expect((await api.sharing(labId, labRelationId)).granted, isTrue);
    expect(
      (await api.setSharing(labId, labRelationId, false)).granted,
      isFalse,
    );
  });
  test(
    'consent and category are separate POSTs; withdrawal has no body',
    () async {
      resource = (r) async {
        switch (r.uri.path) {
          case '/api/v1/consent-records':
            expect(
              r.headers.value(HttpHeaders.ifMatchHeader),
              '"$labPolicyHash"',
            );
            expect(jsonDecode(await utf8.decoder.bind(r).join()), {
              'relationshipId': labRelationId,
              'consentType': 'lab_report_sharing',
              'scope': 'relationship',
              'granted': true,
              'policyVersion': labPolicyVersion,
            });
            await reply(r, 201, labConsent());
          case '/api/v1/data-sharing-permissions':
            expect(jsonDecode(await utf8.decoder.bind(r).join()), {
              'relationshipId': labRelationId,
              'category': 'lab_reports',
              'isGranted': true,
              'consentRecordId': labConsentId,
            });
            await reply(r, 201, labPermission(granted: true));
          default:
            expect(
              r.uri.path,
              '/api/v1/consent-records/$labConsentId/withdraw',
            );
            expect(await r.toList(), isEmpty);
            await reply(r, 204, null);
        }
      };
      final consent = await api.consent(
        labRelationId,
        LabReportCapabilities(labCapabilities()).policy!,
      );
      expect(resourceCalls, 1);
      await api.setPermission(labRelationId, true, consentId: consent.id);
      expect(resourceCalls, 2);
      await api.withdraw(consent.id);
      expect(resourceCalls, 3);
    },
  );
  test('share response without a stored row must be the included default', () {
    expect(LabReportShareResponse(labShare()).granted, isTrue);
    expect(
      () => LabReportShareResponse({...labShare(), 'isGranted': false}),
      throwsA(anything),
    );
    expect(LabReportShareResponse(labShare(granted: false)).id, isNotNull);
  });
  test(
    'permission revoke can preserve no consent; no active/policy POST required',
    () async {
      resource = (r) async {
        expect(r.method, 'PATCH');
        expect(r.uri.path, '/api/v1/data-sharing-permissions/$labPermissionId');
        expect(jsonDecode(await utf8.decoder.bind(r).join()), {
          'isGranted': false,
          'consentRecordId': null,
        });
        await reply(r, 200, labPermission(granted: false, consentId: null));
      };
      final result = await api.setPermission(
        labRelationId,
        false,
        current: DietitianApi.parsePermission(labPermission(granted: true)),
      );
      expect(result.isGranted, isFalse);
      expect(resourceCalls, 1);
    },
  );
}

class _Store implements RefreshTokenStore {
  StoredRefreshToken? value;
  @override
  Future<StoredRefreshToken?> read() async => value;
  @override
  Future<void> write(StoredRefreshToken v) async {
    value = v;
  }

  @override
  Future<void> clear() async {
    value = null;
  }
}
