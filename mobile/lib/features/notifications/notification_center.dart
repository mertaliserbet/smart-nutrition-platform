import 'dart:async';

import 'package:flutter/material.dart';

import '../appearance/limely_palette.dart';
import '../onboarding/onboarding_theme.dart';
import 'notification_feed.dart';
import 'notifications_page.dart';

/// One signed-in user's unread count, shared by the bells on every tab.
class NotificationCenter extends ChangeNotifier {
  NotificationCenter(
    this.feed, {
    required this.onViewPlan,
    required this.onClosed,
    this.now = DateTime.now,
  });
  final NotificationFeed feed;
  final VoidCallback onViewPlan, onClosed;
  final DateTime Function() now;
  static const _reuse = Duration(minutes: 5);

  int _unread = 0, _revision = 0;
  DateTime? _loadedAt;
  bool _disposed = false, _open = false;
  int get unread => _unread;

  /// Reads several records, so a recent result is reused unless [force]d.
  Future<void> load({bool force = false}) async {
    final loadedAt = _loadedAt, started = now();
    if (_disposed ||
        !feed.session.isAuthenticated ||
        (!force &&
            loadedAt != null &&
            started.difference(loadedAt).abs() < _reuse)) {
      return;
    }
    _loadedAt = started;
    final revision = ++_revision;
    final result = await feed.load(now: started);
    if (_disposed || revision != _revision) return;
    // Keep the last known count when nothing could be read.
    if (result.missingSources > 0) _loadedAt = null;
    if (!result.failed && result.unread != _unread) {
      _unread = result.unread;
      notifyListeners();
    }
  }

  Future<void> open(BuildContext context) async {
    if (_open || _disposed || !feed.session.isAuthenticated) return;
    _open = true;
    final viewPlan = await Navigator.of(context).push<bool>(
      MaterialPageRoute<bool>(
        builder: (_) => NotificationsPage(feed: feed, now: now),
      ),
    );
    _open = false;
    if (_disposed) return;
    unawaited(load(force: true));
    viewPlan == true ? onViewPlan() : onClosed();
  }

  @override
  void dispose() {
    _disposed = true;
    super.dispose();
  }
}

class NotificationScope extends InheritedNotifier<NotificationCenter> {
  const NotificationScope({
    required NotificationCenter? center,
    required super.child,
    super.key,
  }) : super(notifier: center);

  static NotificationCenter? maybeOf(BuildContext context) =>
      context.dependOnInheritedWidgetOfExactType<NotificationScope>()?.notifier;
}

class NotificationBell extends StatelessWidget {
  const NotificationBell({super.key});

  @override
  Widget build(BuildContext context) {
    final center = NotificationScope.maybeOf(context);
    final unread = center?.unread ?? 0;
    return IconButton(
      onPressed: center == null ? null : () => center.open(context),
      tooltip: unread == 0 ? 'Bildirimler' : 'Bildirimler, $unread yeni',
      constraints: const BoxConstraints.tightFor(width: 48, height: 48),
      padding: EdgeInsets.zero,
      icon: Badge(
        isLabelVisible: unread > 0,
        backgroundColor: LimelyPalette.of(context).badge,
        textColor: Colors.white,
        label: ExcludeSemantics(child: Text(unread > 9 ? '9+' : '$unread')),
        child: const OnboardingIcon('bell', size: 26),
      ),
    );
  }
}
