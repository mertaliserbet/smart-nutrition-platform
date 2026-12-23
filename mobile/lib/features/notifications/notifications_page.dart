import 'package:flutter/material.dart';

import '../appearance/limely_palette.dart';
import '../auth/auth_session.dart';
import '../client_tasks/client_task_detail_page.dart';
import '../nutrition/meal_log_detail_page.dart';
import '../onboarding/limely_mascot.dart';
import '../onboarding/onboarding_theme.dart';
import 'notification_feed.dart';

/// Pops with true when the user wants to see the program.
class NotificationsPage extends StatefulWidget {
  const NotificationsPage({
    required this.feed,
    this.now = DateTime.now,
    super.key,
  });
  final NotificationFeed feed;
  final DateTime Function() now;

  @override
  State<NotificationsPage> createState() => _NotificationsPageState();
}

class _NotificationsPageState extends State<NotificationsPage>
    with WidgetsBindingObserver {
  late final AuthSession _session = widget.feed.session;
  late final String? _owner = _session.user?.id;
  NotificationResult? _result;
  bool _loading = false;
  int _revision = 0;
  bool _foreground =
      WidgetsBinding.instance.lifecycleState == null ||
      WidgetsBinding.instance.lifecycleState == AppLifecycleState.resumed;
  bool get _authorized =>
      _foreground &&
      _owner != null &&
      _session.isAuthenticated &&
      _session.user?.id == _owner;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    _session.addListener(_sessionChanged);
    _load();
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _session.removeListener(_sessionChanged);
    super.dispose();
  }

  void _clear() {
    ++_revision;
    _loading = false;
    _result = null;
  }

  void _sessionChanged() {
    if (!mounted) return;
    if (!_authorized) {
      setState(_clear);
    } else if (_result == null) {
      _load();
    }
  }

  /// Comments and tasks stay out of the app switcher, as on other pages.
  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    setState(_clear);
    _load();
  }

  Future<void> _load() async {
    if (_loading || !_authorized) return;
    final revision = ++_revision;
    setState(() => _loading = true);
    final result = await widget.feed.load(now: widget.now());
    if (!mounted || !_authorized || revision != _revision) return;
    setState(() {
      _loading = false;
      _result = result;
    });
    // The dots stay for this visit; the next one starts without them.
    await widget.feed.markSeen(result);
  }

  Future<void> _open(NotificationItem item) async {
    if (!_authorized) return;
    if (item.kind == NotificationKind.plan) {
      Navigator.pop(context, true);
      return;
    }
    await Navigator.of(context).push<void>(
      MaterialPageRoute<void>(
        builder: (_) => item.kind == NotificationKind.task
            ? ClientTaskDetailPage(
                api: widget.feed.tasks,
                taskId: item.targetId,
              )
            : MealLogDetailPage(id: item.targetId, api: widget.feed.meals),
      ),
    );
    if (mounted) await _load();
  }

  @override
  Widget build(BuildContext context) {
    final result = _result;
    return Theme(
      data: OnboardingTheme.data,
      child: Scaffold(
        backgroundColor: OnboardingTheme.background,
        appBar: AppBar(
          backgroundColor: OnboardingTheme.background,
          surfaceTintColor: Colors.transparent,
          leading: IconButton(
            onPressed: () => Navigator.maybePop(context),
            tooltip: 'Geri',
            icon: const OnboardingIcon('arrow-left', size: 26),
          ),
          title: Text('Bildirimler', style: OnboardingTheme.heading(22)),
        ),
        body: RefreshIndicator(
          onRefresh: _load,
          child: ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.fromLTRB(18, 8, 18, 28),
            children: [
              if (!_authorized)
                const Text('Bildirimlerini görmek için yeniden giriş yap.')
              else if (result == null)
                const LinearProgressIndicator(
                  semanticsLabel: 'Bildirimler yükleniyor',
                )
              else if (result.failed)
                _Message(
                  title: 'Bildirimler yüklenemedi',
                  text: 'Bağlantını kontrol edip yeniden dene.',
                  onRetry: _loading ? null : _load,
                )
              else ...[
                if (result.missingSources > 0)
                  _Message(
                    title: 'Bazı bildirimler yüklenemedi',
                    text: 'Liste eksik olabilir.',
                    onRetry: _loading ? null : _load,
                  ),
                if (result.items.isEmpty && result.missingSources == 0)
                  const _Empty(),
                for (final item in result.items)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 10),
                    child: _NotificationTile(
                      item: item,
                      now: widget.now().toLocal(),
                      onTap: () => _open(item),
                    ),
                  ),
              ],
            ],
          ),
        ),
      ),
    );
  }
}

class _Empty extends StatelessWidget {
  const _Empty();

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.only(top: 48),
    child: Column(
      children: [
        const LimelyMascot(size: 170, pose: 'goz-kirpma'),
        const SizedBox(height: 16),
        Text(
          'Şimdilik yeni bir şey yok',
          textAlign: TextAlign.center,
          style: OnboardingTheme.heading(22),
        ),
        const SizedBox(height: 8),
        const Text(
          'Diyetisyeninin görevleri, yorumları ve programların burada görünür.',
          textAlign: TextAlign.center,
          style: OnboardingTheme.body,
        ),
      ],
    ),
  );
}

class _Message extends StatelessWidget {
  const _Message({
    required this.title,
    required this.text,
    required this.onRetry,
  });
  final String title, text;
  final VoidCallback? onRetry;

  @override
  Widget build(BuildContext context) => Semantics(
    liveRegion: true,
    child: Container(
      margin: const EdgeInsets.only(bottom: 14),
      padding: const EdgeInsets.fromLTRB(16, 14, 16, 6),
      decoration: BoxDecoration(
        color: LimelyPalette.of(context).soft,
        borderRadius: BorderRadius.circular(18),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            title,
            style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700),
          ),
          Text(text, style: OnboardingTheme.hint),
          TextButton(onPressed: onRetry, child: const Text('Tekrar dene')),
        ],
      ),
    ),
  );
}

class _NotificationTile extends StatelessWidget {
  const _NotificationTile({
    required this.item,
    required this.now,
    required this.onTap,
  });
  final NotificationItem item;
  final DateTime now;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) => Material(
    color: item.unread ? Colors.white : OnboardingTheme.background,
    shape: RoundedRectangleBorder(
      borderRadius: BorderRadius.circular(20),
      side: BorderSide(
        color: item.unread
            ? OnboardingTheme.selectedBorder
            : OnboardingTheme.border,
      ),
    ),
    clipBehavior: Clip.antiAlias,
    child: Semantics(
      button: true,
      child: InkWell(
        onTap: onTap,
        child: Padding(
          padding: const EdgeInsets.all(14),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              CircleAvatar(
                radius: 21,
                backgroundColor: LimelyPalette.of(context).soft,
                child: OnboardingIcon(switch (item.kind) {
                  NotificationKind.task => 'clipboard-check',
                  NotificationKind.comment => 'message-circle',
                  NotificationKind.plan => 'calendar-days',
                }, size: 22),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      item.title,
                      style: const TextStyle(
                        fontSize: 16,
                        fontWeight: FontWeight.w700,
                      ),
                    ),
                    const SizedBox(height: 2),
                    Text(
                      item.body,
                      maxLines: 2,
                      overflow: TextOverflow.ellipsis,
                      style: OnboardingTheme.hint,
                    ),
                    const SizedBox(height: 6),
                    Text(
                      notificationTime(item.at, now),
                      style: const TextStyle(
                        fontSize: 12,
                        color: OnboardingTheme.muted,
                      ),
                    ),
                  ],
                ),
              ),
              if (item.unread)
                Semantics(
                  label: 'Yeni',
                  child: Container(
                    width: 10,
                    height: 10,
                    margin: const EdgeInsets.only(left: 8, top: 6),
                    decoration: const BoxDecoration(
                      shape: BoxShape.circle,
                      color: Color(0xFF3D7756),
                    ),
                  ),
                ),
            ],
          ),
        ),
      ),
    ),
  );
}

String notificationTime(DateTime at, DateTime now) {
  const months = [
    'Ocak',
    'Şubat',
    'Mart',
    'Nisan',
    'Mayıs',
    'Haziran',
    'Temmuz',
    'Ağustos',
    'Eylül',
    'Ekim',
    'Kasım',
    'Aralık',
  ];
  final local = at.toLocal();
  final days = DateTime.utc(
    now.year,
    now.month,
    now.day,
  ).difference(DateTime.utc(local.year, local.month, local.day)).inDays;
  if (days == 0) {
    return 'Bugün ${local.hour.toString().padLeft(2, '0')}:${local.minute.toString().padLeft(2, '0')}';
  }
  if (days == 1) return 'Dün';
  return '${local.day} ${months[local.month - 1]}';
}
