import 'dart:async';
import 'dart:io';
import 'dart:typed_data';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/network/document_download.dart';
import 'package:smart_nutrition_mobile/core/network/document_upload.dart';
import 'package:smart_nutrition_mobile/core/network/document_transfer_policy.dart';
import 'lab_report_test_support.dart' show labId;

void main() {
  late HttpServer server;
  late Uri origin;
  late Future<void> Function(HttpRequest) handler;
  int calls = 0;
  setUp(() async {
    calls = 0;
    server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    origin = Uri.parse('http://127.0.0.1:${server.port}');
    handler = (_) async {};
    server.listen((request) async {
      calls++;
      try {
        await handler(request);
      } on IOException {
        /* Expected disconnect after abort. */
      }
    });
  });
  tearDown(() => server.close(force: true));
  void documentHeaders(HttpResponse response, int length) {
    response.headers.contentType = ContentType('application', 'pdf');
    response.headers.set('Cache-Control', 'no-store');
    response.headers.set('X-Content-Type-Options', 'nosniff');
    response.contentLength = length;
    response.bufferOutput = false;
  }

  test(
    'document defaults have an idle limit and a bounded total, independent of API connection timeout',
    () {
      const policy = DocumentTransferPolicy();
      expect(policy.idleTimeout, const Duration(seconds: 60));
      expect(policy.maxDuration, const Duration(minutes: 10));
    },
  );
  test('progressing download can exceed the connection budget', () async {
    handler = (request) async {
      documentHeaders(request.response, 6);
      for (var i = 0; i < 6; i++) {
        request.response.add([i]);
        await request.response.flush();
        await Future<void>.delayed(const Duration(milliseconds: 100));
      }
      await request.response.close();
    };
    final request = ApiDocumentDownload(
      labId,
      'application/pdf',
      6,
      transferPolicy: const DocumentTransferPolicy(
        idleTimeout: Duration(milliseconds: 500),
        maxDuration: Duration(seconds: 3),
      ),
    );
    final watch = Stopwatch()..start();
    final response = await request.send(
      accessToken: 'synthetic',
      baseUri: origin,
      timeout: const Duration(milliseconds: 100),
      onUnauthorized: () {},
    );
    expect(response.statusCode, 200);
    expect((response.body as DownloadedDocument).bytes, [0, 1, 2, 3, 4, 5]);
    expect(watch.elapsedMilliseconds, greaterThan(100));
    expect(calls, 1);
  });
  test('20 MiB download tolerates a progressing throttled stream', () async {
    const size = 20 * 1024 * 1024;
    final chunk = Uint8List(64 * 1024)..fillRange(0, 64 * 1024, 42);
    handler = (request) async {
      documentHeaders(request.response, size);
      for (var sent = 0; sent < size; sent += chunk.length) {
        request.response.add(chunk);
        await request.response.flush();
        await Future<void>.delayed(const Duration(milliseconds: 2));
      }
      await request.response.close();
    };
    final request = ApiDocumentDownload(
      labId,
      'application/pdf',
      size,
      transferPolicy: const DocumentTransferPolicy(
        idleTimeout: Duration(seconds: 2),
        maxDuration: Duration(seconds: 15),
      ),
    );
    final watch = Stopwatch()..start();
    final response = await request.send(
      accessToken: 'synthetic',
      baseUri: origin,
      timeout: const Duration(milliseconds: 100),
      onUnauthorized: () {},
    );
    final bytes = (response.body as DownloadedDocument).bytes;
    expect(bytes.length, size);
    expect(bytes.every((byte) => byte == 42), isTrue);
    expect(watch.elapsedMilliseconds, greaterThan(100));
    expect(calls, 1);
  });
  test('20 MiB upload completes once with a throttled receiver', () async {
    const size = 20 * 1024 * 1024;
    var received = 0;
    handler = (request) async {
      await for (final chunk in request) {
        received += chunk.length;
        await Future<void>.delayed(const Duration(milliseconds: 2));
      }
      request.response.statusCode = 201;
      request.response.headers.contentType = ContentType.json;
      request.response.write('{}');
      await request.response.close();
    };
    final progress = <double>[];
    final upload = ApiDocumentUpload(
      Uint8List(size),
      'application/pdf',
      onProgress: progress.add,
      transferPolicy: const DocumentTransferPolicy(
        idleTimeout: Duration(seconds: 2),
        maxDuration: Duration(seconds: 15),
      ),
    );
    final response = await upload.send(
      path: '/api/v1/lab-reports',
      accessToken: 'synthetic',
      baseUri: origin,
      timeout: const Duration(milliseconds: 100),
      onUnauthorized: () {},
    );
    expect(response.statusCode, 201);
    expect(received, greaterThan(size));
    expect(received, lessThanOrEqualTo(size + 64 * 1024));
    expect(progress.last, 1);
    expect(calls, 1);
  });
  test('mid-stream download disconnect fails without retry', () async {
    handler = (request) async {
      final socket = await request.response.detachSocket(writeHeaders: false);
      socket.write(
        'HTTP/1.1 200 OK\r\nContent-Type: application/pdf\r\n'
        'Content-Length: 1048576\r\nCache-Control: no-store\r\n'
        'X-Content-Type-Options: nosniff\r\n\r\n',
      );
      socket.add([1, 2, 3]);
      await socket.flush();
      socket.destroy();
    };
    final request = ApiDocumentDownload(labId, 'application/pdf', 1024 * 1024);
    await expectLater(
      request.send(
        accessToken: 'synthetic',
        baseUri: origin,
        timeout: const Duration(seconds: 2),
        onUnauthorized: () {},
      ),
      throwsA(isA<IOException>()),
    );
    expect(calls, 1);
  });
  test('lost upload response fails without repeating the POST', () async {
    handler = (request) async {
      await request.drain<void>();
      final socket = await request.response.detachSocket(writeHeaders: false);
      socket.destroy();
    };
    final upload = ApiDocumentUpload(Uint8List(1024 * 1024), 'application/pdf');
    await expectLater(
      upload.send(
        path: '/api/v1/lab-reports',
        accessToken: 'synthetic',
        baseUri: origin,
        timeout: const Duration(seconds: 2),
        onUnauthorized: () {},
      ),
      throwsA(isA<IOException>()),
    );
    expect(calls, 1);
  });
  test(
    'upload response wait can exceed connection budget while within document idle budget',
    () async {
      handler = (request) async {
        await request.drain<void>();
        await Future<void>.delayed(const Duration(milliseconds: 250));
        request.response.statusCode = 201;
        request.response.headers.contentType = ContentType.json;
        request.response.write('{}');
        await request.response.close();
      };
      final upload = ApiDocumentUpload(
        Uint8List(32768),
        'application/pdf',
        transferPolicy: const DocumentTransferPolicy(
          idleTimeout: Duration(seconds: 1),
          maxDuration: Duration(seconds: 3),
        ),
      );
      final result = await upload.send(
        path: '/api/v1/lab-reports',
        accessToken: 'synthetic',
        baseUri: origin,
        timeout: const Duration(milliseconds: 100),
        onUnauthorized: () {},
      );
      expect(result.statusCode, 201);
      expect(calls, 1);
    },
  );
  test('stalled upload response times out and never repeats POST', () async {
    handler = (request) async {
      await request.drain<void>();
      await Future<void>.delayed(const Duration(milliseconds: 350));
      await request.response.close();
    };
    final progress = <double>[];
    final upload = ApiDocumentUpload(
      Uint8List(32768),
      'application/pdf',
      onProgress: progress.add,
      transferPolicy: const DocumentTransferPolicy(
        idleTimeout: Duration(milliseconds: 100),
        maxDuration: Duration(seconds: 2),
      ),
    );
    await expectLater(
      upload.send(
        path: '/api/v1/lab-reports',
        accessToken: 'synthetic',
        baseUri: origin,
        timeout: const Duration(seconds: 1),
        onUnauthorized: () {},
      ),
      throwsA(isA<TimeoutException>()),
    );
    expect(progress.last, 1);
    expect(calls, 1);
  });
  test(
    'download idle timeout aborts a response with no further bytes',
    () async {
      handler = (request) async {
        documentHeaders(request.response, 100);
        request.response.add([1]);
        await request.response.flush();
        await Future<void>.delayed(const Duration(milliseconds: 350));
        await request.response.close();
      };
      final request = ApiDocumentDownload(
        labId,
        'application/pdf',
        100,
        transferPolicy: const DocumentTransferPolicy(
          idleTimeout: Duration(milliseconds: 100),
          maxDuration: Duration(seconds: 2),
        ),
      );
      await expectLater(
        request.send(
          accessToken: 'synthetic',
          baseUri: origin,
          timeout: const Duration(seconds: 1),
          onUnauthorized: () {},
        ),
        throwsA(isA<TimeoutException>()),
      );
      expect(calls, 1);
    },
  );
  test('continuous progress cannot bypass the hard maximum', () async {
    handler = (request) async {
      documentHeaders(request.response, 30);
      for (var i = 0; i < 30; i++) {
        request.response.add([1]);
        await request.response.flush();
        await Future<void>.delayed(const Duration(milliseconds: 40));
      }
      await request.response.close();
    };
    final request = ApiDocumentDownload(
      labId,
      'application/pdf',
      30,
      transferPolicy: const DocumentTransferPolicy(
        idleTimeout: Duration(milliseconds: 500),
        maxDuration: Duration(milliseconds: 250),
      ),
    );
    await expectLater(
      request.send(
        accessToken: 'synthetic',
        baseUri: origin,
        timeout: const Duration(seconds: 1),
        onUnauthorized: () {},
      ),
      throwsA(
        isA<TimeoutException>().having(
          (e) => e.message,
          'reason',
          contains('limit exceeded'),
        ),
      ),
    );
    expect(calls, 1);
  });
  test(
    'explicit cancellation closes the active download without retry',
    () async {
      final headersSent = Completer<void>();
      handler = (request) async {
        documentHeaders(request.response, 100);
        request.response.add([1]);
        await request.response.flush();
        headersSent.complete();
        await Future<void>.delayed(const Duration(milliseconds: 350));
        await request.response.close();
      };
      final request = ApiDocumentDownload(labId, 'application/pdf', 100);
      final result = request.send(
        accessToken: 'synthetic',
        baseUri: origin,
        timeout: const Duration(seconds: 1),
        onUnauthorized: () {},
      );
      final expectation = expectLater(result, throwsA(isA<IOException>()));
      await headersSent.future;
      request.cancel();
      await expectation;
      expect(calls, 1);
    },
  );
}
