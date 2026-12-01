import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:math';
import 'dart:typed_data';
import 'api_config.dart';
import 'json_api.dart';
import 'document_transfer_policy.dart';

/// A single explicit lab document POST. There is no server idempotency contract:
/// cancellation, timeout or a lost response must never trigger an automatic retry.
class ApiDocumentUpload {
  ApiDocumentUpload(
    Uint8List bytes,
    this.mimeType, {
    this.labName,
    this.collectedDate,
    this.onProgress,
    this.transferPolicy = const DocumentTransferPolicy(),
  }) : bytes = Uint8List.fromList(bytes).asUnmodifiableView();
  final Uint8List bytes;
  final String mimeType;
  final String? labName, collectedDate;
  final void Function(double value)? onProgress;
  final DocumentTransferPolicy transferPolicy;
  HttpClient? _client;
  bool _cancelled = false;
  void cancel() {
    _cancelled = true;
    _client?.close(force: true);
  }

  Future<JsonApiResponse> send({
    required String path,
    required String accessToken,
    required Uri baseUri,
    required Duration timeout,
    required void Function() onUnauthorized,
  }) async {
    if (_cancelled) throw const HttpException('Upload cancelled.');
    if (path != '/api/v1/lab-reports' ||
        bytes.isEmpty ||
        bytes.length > 20 * 1024 * 1024 ||
        !['application/pdf', 'image/jpeg', 'image/png'].contains(mimeType) ||
        labName != null &&
            (labName!.runes.length > 200 || labName!.contains('\u0000')) ||
        collectedDate != null &&
            !RegExp(r'^\d{4}-\d{2}-\d{2}$').hasMatch(collectedDate!)) {
      throw const FormatException('Invalid document upload.');
    }
    final origin = ApiConfig.validate(baseUri.toString());
    final boundary =
        'lab-${List.generate(16, (_) => Random.secure().nextInt(256).toRadixString(16).padLeft(2, '0')).join()}';
    final extension = switch (mimeType) {
      'application/pdf' => 'pdf',
      'image/png' => 'png',
      _ => 'jpg',
    };
    final header = StringBuffer();
    for (final field in {
      'labName': labName,
      'collectedDate': collectedDate,
    }.entries) {
      if (field.value != null) {
        header.write(
          '--$boundary\r\nContent-Disposition: form-data; name="${field.key}"\r\n\r\n${field.value}\r\n',
        );
      }
    }
    // A generic name avoids sending personal names embedded in the local filename.
    header.write(
      '--$boundary\r\nContent-Disposition: form-data; name="document"; filename="tahlil-belgesi.$extension"\r\nContent-Type: $mimeType\r\n\r\n',
    );
    final prefix = utf8.encode(header.toString()),
        suffix = utf8.encode('\r\n--$boundary--\r\n');
    if (prefix.length + suffix.length > 64 * 1024) {
      throw const FormatException('Invalid upload envelope.');
    }
    final client = HttpClient(context: ApiConfig.developmentSecurityContext)
      ..connectionTimeout = timeout;
    _client = client;
    try {
      return await transferPolicy.run((progress) async {
        final r = await client.postUrl(origin.resolve(path));
        r.followRedirects = false;
        r.headers.set(HttpHeaders.authorizationHeader, 'Bearer $accessToken');
        r.headers.set('X-Profile-Context', 'client');
        r.headers.set(HttpHeaders.acceptHeader, 'application/json');
        r.headers.contentType = ContentType(
          'multipart',
          'form-data',
          parameters: {'boundary': boundary},
        );
        r.contentLength = prefix.length + bytes.length + suffix.length;
        r.add(prefix);
        onProgress?.call(0);
        for (var offset = 0; offset < bytes.length; offset += 16384) {
          if (_cancelled) throw const HttpException('Upload cancelled.');
          r.add(
            Uint8List.sublistView(
              bytes,
              offset,
              min(bytes.length, offset + 16384),
            ),
          );
          await r.flush();
          progress();
          onProgress?.call(min(1, (offset + 16384) / bytes.length));
        }
        r.add(suffix);
        final response = await r.close();
        progress();
        if (response.statusCode == 401) {
          onUnauthorized();
          return (
            statusCode: 401,
            body: null,
            hasBody: false,
            retryAfter: null,
          );
        }
        final data = <int>[];
        await for (final chunk in response) {
          if (data.length + chunk.length > 65536) {
            throw const FormatException('Invalid upload response.');
          }
          data.addAll(chunk);
          if (chunk.isNotEmpty) progress();
        }
        Object? body;
        try {
          if (response.headers.contentType?.mimeType == 'application/json') {
            body = jsonDecode(utf8.decode(data));
          }
        } on FormatException {
          body = null;
        }
        final retry = int.tryParse(
          response.headers.value(HttpHeaders.retryAfterHeader) ?? '',
        );
        return (
          statusCode: response.statusCode,
          body: body,
          hasBody: data.isNotEmpty,
          retryAfter: retry != null && retry >= 0
              ? Duration(seconds: retry)
              : null,
        );
      }, () => client.close(force: true));
    } finally {
      _client = null;
      client.close(force: true);
    }
  }
}
