import 'dart:convert';
import 'dart:io';
import 'dart:math';
import 'dart:typed_data';

import 'api_config.dart';
import 'json_api.dart';

/// One bounded JPEG/PNG upload. No filename/path, cookies, retries or redirects.
class ApiImageUpload {
  ApiImageUpload(Uint8List bytes, this.mimeType, this.requestId)
    : bytes = Uint8List.fromList(bytes);
  final Uint8List bytes;
  final String mimeType, requestId;

  Future<JsonApiResponse> send({
    required String path,
    required String accessToken,
    required Uri baseUri,
    required Duration timeout,
    required void Function() onUnauthorized,
  }) async {
    if (path != '/api/v1/food-analyses' ||
        !const ['image/jpeg', 'image/png'].contains(mimeType) ||
        bytes.isEmpty ||
        bytes.length > 4 * 1024 * 1024 ||
        !RegExp(
          r'^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$',
        ).hasMatch(requestId) ||
        requestId == '00000000-0000-0000-0000-000000000000') {
      throw const FormatException('Invalid image upload.');
    }
    final origin = ApiConfig.validate(baseUri.toString());
    final boundary =
        'nutrition-${List.generate(16, (_) => Random.secure().nextInt(256).toRadixString(16)).join()}';
    final prefix = utf8.encode(
      '--$boundary\r\nContent-Disposition: form-data; name="image"; filename="meal.${mimeType == 'image/png' ? 'png' : 'jpg'}"\r\nContent-Type: $mimeType\r\n\r\n',
    );
    final suffix = utf8.encode('\r\n--$boundary--\r\n');
    final client = HttpClient(context: ApiConfig.developmentSecurityContext)
      ..connectionTimeout = timeout;
    try {
      return await (() async {
        final request = await client.postUrl(origin.resolve(path));
        request.followRedirects = false;
        request.headers.set(
          HttpHeaders.authorizationHeader,
          'Bearer $accessToken',
        );
        request.headers.set('X-Profile-Context', 'client');
        request.headers.set('Idempotency-Key', requestId);
        request.headers.set(HttpHeaders.acceptHeader, 'application/json');
        request.headers.contentType = ContentType(
          'multipart',
          'form-data',
          parameters: {'boundary': boundary},
        );
        request.contentLength = prefix.length + bytes.length + suffix.length;
        request.add(prefix);
        request.add(bytes);
        request.add(suffix);
        final response = await request.close();
        if (response.statusCode == 401) {
          onUnauthorized();
          return (
            statusCode: 401,
            body: null,
            hasBody: false,
            retryAfter: null,
          );
        }
        final retrySeconds = int.tryParse(
          response.headers.value(HttpHeaders.retryAfterHeader) ?? '',
        );
        final data = <int>[];
        await for (final chunk in response) {
          if (data.length + chunk.length > 65536) {
            throw const FormatException('Invalid upload response.');
          }
          data.addAll(chunk);
        }
        Object? body;
        try {
          if (response.headers.contentType?.mimeType == 'application/json') {
            body = jsonDecode(utf8.decode(data));
          }
        } on FormatException {
          body = null;
        }
        return (
          statusCode: response.statusCode,
          body: body,
          hasBody: data.isNotEmpty,
          retryAfter: retrySeconds != null && retrySeconds >= 0
              ? Duration(seconds: retrySeconds)
              : null,
        );
      })().timeout(timeout);
    } finally {
      client.close(force: true);
    }
  }
}
