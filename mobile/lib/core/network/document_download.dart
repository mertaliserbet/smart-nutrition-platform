import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';
import 'api_config.dart';
import 'json_api.dart';
import 'document_transfer_policy.dart';

class DownloadedDocument {
  DownloadedDocument(Uint8List bytes, this.mediaType)
    : bytes = bytes.asUnmodifiableView();
  final Uint8List bytes;
  final String mediaType;
}

/// Authenticated, bounded memory download. No URL is returned to another app,
/// no credentials follow redirects, and no original is saved to shared storage.
class ApiDocumentDownload {
  ApiDocumentDownload(
    this.reportId,
    this.mediaType,
    this.expectedSize, {
    this.transferPolicy = const DocumentTransferPolicy(),
  });
  final DocumentTransferPolicy transferPolicy;
  final String reportId, mediaType;
  final int expectedSize;
  String get path => '/api/v1/lab-reports/$reportId/document';
  HttpClient? _client;
  bool _cancelled = false;
  void cancel() {
    _cancelled = true;
    _client?.close(force: true);
  }

  Future<JsonApiResponse> send({
    required String accessToken,
    required Uri baseUri,
    required Duration timeout,
    required void Function() onUnauthorized,
  }) async {
    if (_cancelled) throw const HttpException('Download cancelled.');
    if (!RegExp(
          r'^[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}$',
        ).hasMatch(reportId) ||
        expectedSize < 1 ||
        expectedSize > 20 * 1024 * 1024 ||
        !['application/pdf', 'image/jpeg', 'image/png'].contains(mediaType)) {
      throw const FormatException('Invalid document download.');
    }
    final origin = ApiConfig.validate(baseUri.toString());
    final client = HttpClient(context: ApiConfig.developmentSecurityContext)
      ..connectionTimeout = timeout;
    _client = client;
    try {
      return await transferPolicy.run((progress) async {
        final request = await client.getUrl(origin.resolve(path));
        request.followRedirects = false;
        request.headers.set(
          HttpHeaders.authorizationHeader,
          'Bearer $accessToken',
        );
        request.headers.set('X-Profile-Context', 'client');
        request.headers.set(HttpHeaders.acceptHeader, mediaType);
        final response = await request.close();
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
        final success = response.statusCode == 200;
        if (success &&
            (response.headers.contentType?.mimeType != mediaType ||
                response.contentLength != expectedSize ||
                !(response.headers.value('cache-control') ?? '')
                    .split(',')
                    .any((s) => s.trim().toLowerCase() == 'no-store') ||
                response.headers
                        .value('x-content-type-options')
                        ?.toLowerCase() !=
                    'nosniff')) {
          throw const FormatException('Invalid document response.');
        }
        final data = BytesBuilder(copy: false);
        final limit = success ? expectedSize : 65536;
        await for (final chunk in response) {
          if (_cancelled) throw const HttpException('Download cancelled.');
          if (data.length + chunk.length > limit) {
            throw const FormatException('Invalid document length.');
          }
          data.add(chunk);
          if (chunk.isNotEmpty) progress();
        }
        final bytes = data.takeBytes();
        Object? body;
        if (success) {
          if (bytes.length != expectedSize) {
            throw const FormatException('Incomplete document.');
          }
          body = DownloadedDocument(bytes, mediaType);
        } else if (response.headers.contentType?.mimeType ==
            'application/json') {
          try {
            body = jsonDecode(utf8.decode(bytes));
          } on FormatException {
            body = null;
          }
        }
        return (
          statusCode: response.statusCode,
          body: body,
          hasBody: bytes.isNotEmpty,
          retryAfter: null,
        );
      }, () => client.close(force: true));
    } finally {
      _client = null;
      client.close(force: true);
    }
  }
}
