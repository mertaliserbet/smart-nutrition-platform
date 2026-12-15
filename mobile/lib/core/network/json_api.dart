import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'api_config.dart';

typedef JsonApiResponse = ({
  int statusCode,
  Object? body,
  bool hasBody,
  Duration? retryAfter,
});

// No cookies, redirects, automatic retries or credential/response logging.
Future<JsonApiResponse> postJson({
  required String path,
  required Map<String, String> payload,
  String? accessToken,
  String? profileContext,
  Uri? baseUri,
  Duration timeout = const Duration(seconds: 20),
  void Function()? onRequestSending,
  void Function()? onUnauthorized,
}) => requestJson(
  method: 'POST',
  path: path,
  payload: payload,
  accessToken: accessToken,
  profileContext: profileContext,
  baseUri: baseUri,
  timeout: timeout,
  onRequestSending: onRequestSending,
  onUnauthorized: onUnauthorized,
);

Future<JsonApiResponse> getJson({
  required String path,
  required String accessToken,
  String? profileContext,
  Uri? baseUri,
  Duration timeout = const Duration(seconds: 20),
  void Function()? onUnauthorized,
}) => requestJson(
  method: 'GET',
  path: path,
  accessToken: accessToken,
  profileContext: profileContext,
  baseUri: baseUri,
  timeout: timeout,
  onUnauthorized: onUnauthorized,
);

Future<JsonApiResponse> requestJson({
  required String method,
  required String path,
  Map<String, Object?>? payload,
  String? accessToken,
  String? profileContext,
  Uri? baseUri,
  required Duration timeout,
  int maxResponseBytes = 65536,
  String? ifMatch,
  void Function()? onUnauthorized,
  void Function()? onRequestSending,
}) async {
  final origin = baseUri == null
      ? ApiConfig.baseUri
      : ApiConfig.validate(baseUri.toString());
  final client = HttpClient(context: ApiConfig.developmentSecurityContext)
    ..connectionTimeout = timeout;
  try {
    return await (() async {
      // Only relative API paths may receive a bearer credential.
      if (!const ['GET', 'POST', 'PATCH', 'DELETE'].contains(method) ||
          (method == 'GET' && payload != null) ||
          maxResponseBytes <= 0 ||
          !path.startsWith('/api/v1/') ||
          path.startsWith('//') ||
          path.contains('\\') ||
          Uri.parse(path).hasScheme) {
        throw const FormatException('Invalid API path.');
      }
      final request = await client.openUrl(method, origin.resolve(path));
      request.followRedirects = false;
      if (payload != null) {
        request.headers.contentType = ContentType(
          'application',
          'json',
          charset: 'utf-8',
        );
      }
      request.headers.set(HttpHeaders.acceptHeader, 'application/json');
      if (ifMatch != null) {
        request.headers.set(HttpHeaders.ifMatchHeader, ifMatch);
      }
      if (profileContext != null) {
        if (profileContext != 'client' && profileContext != 'dietitian') {
          throw const FormatException('Invalid profile context.');
        }
        request.headers.set('X-Profile-Context', profileContext);
      }
      if (accessToken != null) {
        request.headers.set(
          HttpHeaders.authorizationHeader,
          'Bearer $accessToken',
        );
      }
      onRequestSending?.call();
      if (payload != null) request.write(jsonEncode(payload));
      final response = await request.close();
      // Revoke access immediately, even if the 401 body is broken or stalls.
      if (response.statusCode == 401) {
        onUnauthorized?.call();
        // The status is sufficient to invalidate/recover authentication. Never
        // keep a protected screen open waiting for a stalled challenge body.
        return (statusCode: 401, body: null, hasBody: false, retryAfter: null);
      }
      final retryAfter = _retryAfter(
        response.headers.value(HttpHeaders.retryAfterHeader),
      );
      final bytes = <int>[];
      await for (final chunk in response) {
        if (bytes.length + chunk.length > maxResponseBytes) {
          return (
            statusCode: response.statusCode,
            body: null,
            hasBody: true,
            retryAfter: retryAfter,
          );
        }
        bytes.addAll(chunk);
      }
      Object? body;
      try {
        if (bytes.isNotEmpty &&
            response.headers.contentType?.mimeType == 'application/json') {
          body = jsonDecode(utf8.decode(bytes));
        }
      } on FormatException {
        body = null;
      }
      return (
        statusCode: response.statusCode,
        body: body,
        hasBody: bytes.isNotEmpty,
        retryAfter: retryAfter,
      );
    })().timeout(timeout);
  } finally {
    client.close(force: true);
  }
}

/// Returns [value] when it is a JSON object containing every key in [keys],
/// otherwise null. Every expected key must be present (nullable ones too);
/// fields the backend adds later are ignored, so an additive API change does
/// not reject the whole response. Callers still validate each expected value.
/// [forbidden] names sensitive fields that must never reach this screen
/// (e.g. unverified clinical content); their presence still fails closed.
Map<String, dynamic>? jsonObjectWithKeys(
  Object? value,
  List<String> keys, {
  List<String> forbidden = const [],
}) =>
    value is Map<String, dynamic> &&
        keys.every(value.containsKey) &&
        !forbidden.any(value.containsKey)
    ? value
    : null;

String? apiErrorCode(Object? body) {
  if (body is Map<String, dynamic> && body['requestId'] is String) {
    final error = body['error'];
    if (error is Map<String, dynamic> &&
        error['message'] is String &&
        error['code'] is String) {
      return error['code'] as String;
    }
  }
  return null;
}

Duration? _retryAfter(String? value) {
  if (value == null) return null;
  final seconds = int.tryParse(value);
  if (seconds != null && seconds >= 0) return Duration(seconds: seconds);
  try {
    final delay = HttpDate.parse(value).difference(DateTime.now().toUtc());
    return delay.isNegative ? Duration.zero : delay;
  } on FormatException {
    return null;
  } on HttpException {
    return null;
  }
}
