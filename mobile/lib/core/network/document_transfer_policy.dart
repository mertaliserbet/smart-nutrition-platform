import 'dart:async';

/// The API timeout remains the connection budget. Documents get a separate
/// progress/idle budget plus a hard upper limit, without replaying any request.
class DocumentTransferPolicy {
  const DocumentTransferPolicy({
    this.idleTimeout = const Duration(seconds: 60),
    this.maxDuration = const Duration(minutes: 10),
  });
  final Duration idleTimeout, maxDuration;

  Future<T> run<T>(
    Future<T> Function(void Function() progress) transfer,
    void Function() abort,
  ) async {
    if (idleTimeout <= Duration.zero || maxDuration <= Duration.zero) {
      throw ArgumentError('Invalid document timeout.');
    }
    final expired = Completer<T>();
    bool active = true;
    TimeoutException? expiration;
    Timer? idle;
    void stop(String message) {
      if (active && !expired.isCompleted) {
        expiration = TimeoutException(message);
        expired.completeError(expiration!);
        try {
          abort();
        } catch (_) {
          /* Deadline remains the cause of abort. */
        }
      }
    }

    void progress() {
      if (!active) return;
      idle?.cancel();
      idle = Timer(idleTimeout, () => stop('Document transfer stalled.'));
    }

    final maximum = Timer(
      maxDuration,
      () => stop('Document transfer limit exceeded.'),
    );
    progress();
    try {
      return await Future.any([transfer(progress), expired.future]);
    } catch (_) {
      // Closing an HttpClient may synchronously finish its pending stream with
      // HttpException before the deadline Future wins the scheduling race.
      if (expiration != null) throw expiration!;
      rethrow;
    } finally {
      active = false;
      maximum.cancel();
      idle?.cancel();
    }
  }
}
