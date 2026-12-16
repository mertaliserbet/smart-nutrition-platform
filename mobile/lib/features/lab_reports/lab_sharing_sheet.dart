import 'dart:async';
import 'package:flutter/material.dart';
import '../../core/theme/app_tokens.dart';
import '../dietitians/dietitian_api.dart';
import 'lab_reports_api.dart';
import 'lab_sharing_controller.dart';

Future<void> openLabSharing(
  BuildContext context, {
  required LabReportsApi api,
  required DietitianApi dietitians,
  required RelationshipResponse relationship,
  String? reportId,
}) => showModalBottomSheet<void>(
  context: context,
  isScrollControlled: true,
  useSafeArea: true,
  isDismissible: false,
  enableDrag: false,
  builder: (_) => LabSharingSheet(
    controller: LabSharingController(
      api,
      dietitians,
      relationship,
      reportId: reportId,
    ),
  ),
);

class LabSharingSheet extends StatefulWidget {
  const LabSharingSheet({required this.controller, super.key});
  final LabSharingController controller;
  @override
  State<LabSharingSheet> createState() => _LabSharingSheetState();
}

class _LabSharingSheetState extends State<LabSharingSheet>
    with WidgetsBindingObserver {
  LabSharingController get c => widget.controller;
  bool _foreground = true;
  bool _reloadOnResume = false;
  int _visibility = 0;
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    c.addListener(_changed);
    unawaited(c.load());
  }

  void _changed() {
    if (!mounted) return;
    setState(() {});
    if (_reloadOnResume && _foreground && !c.busy) {
      _reloadOnResume = false;
      unawaited(c.load());
    }
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    _visibility++;
    _reloadOnResume = _foreground;
    c.setForeground(_foreground);
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    c.removeListener(_changed);
    c.dispose();
    super.dispose();
  }

  Future<void> _confirm(
    String title,
    String text,
    Future<void> Function() action,
  ) async {
    if (!c.available) return;
    final visibility = _visibility;
    final yes = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: Text(title),
        content: Text(text),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context, false),
            child: const Text('Vazgeç'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(context, true),
            child: Text(title),
          ),
        ],
      ),
    );
    if (mounted && yes == true && c.available && visibility == _visibility) {
      await action();
    }
  }

  @override
  Widget build(BuildContext context) => PopScope(
    canPop: !c.busy,
    child: SizedBox(
      height: MediaQuery.sizeOf(context).height * .88,
      child: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(
            maxWidth: AppTokens.contentMaxWidth,
          ),
          child: ListView(
            padding: const EdgeInsets.all(16),
            children: [
              Text(
                'Tahlil paylaşımı',
                style: Theme.of(context).textTheme.titleLarge,
              ),
              if (!_foreground || !c.authorized)
                const Text(
                  'Paylaşım bilgileri gizlendi. Oturumunuzu kontrol edin.',
                )
              else ...[
                if (c.busy)
                  const LinearProgressIndicator(
                    semanticsLabel: 'Paylaşım durumu kontrol ediliyor',
                  ),
                if (c.error != null)
                  Text(
                    c.error!,
                    style: TextStyle(
                      color: Theme.of(context).colorScheme.error,
                    ),
                  ),
                if (c.message != null)
                  Semantics(liveRegion: true, child: Text(c.message!)),
                if (!c.ready && !c.busy)
                  TextButton.icon(
                    onPressed: c.load,
                    icon: const Icon(Icons.refresh),
                    label: const Text('Paylaşım durumunu yenile'),
                  ),
                if (c.ready) ...[
                  if (c.relationshipError != null) Text(c.relationshipError!),
                  if (c.capabilityError != null) Text(c.capabilityError!),
                  const SizedBox(height: 8),
                  if (c.enabled) ...[
                    Text(
                      c.activeRelationship
                          ? 'Tahlillerin aktif diyetisyeninle paylaşılıyor.'
                          : 'Bu bağlantı aktif değil; diyetisyen tahlillerini göremez. Onayı geri çekebilirsin.',
                    ),
                    const SizedBox(height: 4),
                    const Text(
                      'Yeni yüklediğin tahliller de güvenlik kontrolünden geçince paylaşılır. İstediğin tahlili diyetisyeninden gizleyebilirsin. Onayı geri çektiğinde erişim hemen kapanır.',
                    ),
                    if (c.consent case final consent?)
                      Text('Onay metni sürümü: ${consent.policyVersion}'),
                    const SizedBox(height: 8),
                    OutlinedButton(
                      onPressed: c.canDisable
                          ? () => _confirm(
                              'Paylaşımı durdur',
                              'Açık onayın geri çekilecek ve diyetisyenin tahlillerine erişimi hemen kapanacak. Diğer paylaşım tercihlerin değişmez.',
                              c.disableSharing,
                            )
                          : null,
                      child: const Text('Paylaşımı durdur'),
                    ),
                  ] else if (!c.activeRelationship)
                    Text(
                      c.relationshipVerified
                          ? 'Tahlil paylaşımı için aktif bir diyetisyen bağlantısı gerekir.'
                          : 'Diyetisyen bağlantısı doğrulanamadı. Durumu yenileyin.',
                    )
                  else if (c.capabilities?.policy case final policy?) ...[
                    const Text(
                      'Tahlillerini diyetisyeninle paylaşmak için bir kez açık onay vermen yeterli. Bu onay şimdiki ve sonra yükleyeceğin bütün tahlillerini kapsar.',
                    ),
                    const SizedBox(height: 8),
                    if (c.capabilities!.isSynthetic)
                      const Text(
                        'YALNIZ SENTETİK TEST — gerçek sağlık verisi kullanmayın.',
                      ),
                    SelectableText(policy.text),
                    Text('Metin sürümü ${policy.version}'),
                    CheckboxListTile(
                      contentPadding: EdgeInsets.zero,
                      value: c.policyReviewed,
                      onChanged: c.available
                          ? (v) => c.reviewPolicy(v ?? false)
                          : null,
                      title: const Text(
                        'Metni okudum; tahlillerimin aktif diyetisyenimle paylaşılmasına açık onay veriyorum.',
                      ),
                    ),
                    FilledButton(
                      onPressed: c.canEnable ? c.enableSharing : null,
                      child: const Text('Onayla ve paylaş'),
                    ),
                    if (c.capabilities?.canShare != true)
                      const Text('Tahlil paylaşımı şu anda açılamıyor.'),
                  ] else
                    const Text(
                      'Güncel açık onay metni alınamadığı için paylaşım açılamıyor. Durumu yenileyin.',
                    ),
                  if (!c.enabled &&
                      (c.permission?.isGranted == true || c.consent != null))
                    TextButton(
                      onPressed: c.canDisable
                          ? () => _confirm(
                              'Önceki onayı geri çek',
                              'Önceki açık onayın ve ona bağlı tahlil izni geri çekilecek.',
                              c.disableSharing,
                            )
                          : null,
                      child: const Text('Önceki onayı geri çek'),
                    ),
                  if (c.reportId != null) ...[
                    const Divider(height: 32),
                    Text(
                      'Bu tahlil',
                      style: Theme.of(context).textTheme.titleMedium,
                    ),
                    if (c.documentError != null) Text(c.documentError!),
                    if (c.shareReady)
                      SwitchListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('Diyetisyenimden gizle'),
                        subtitle: Text(c.accessLabel),
                        value: c.share?.granted != true,
                        onChanged:
                            (c.share?.granted == true
                                ? c.canHideDocument
                                : c.canUnhideDocument)
                            ? (hide) => c.setDocumentSharing(!hide)
                            : null,
                      ),
                  ],
                ],
              ],
              const SizedBox(height: 16),
              TextButton(
                onPressed: c.busy ? null : () => Navigator.pop(context),
                child: const Text('Kapat'),
              ),
            ],
          ),
        ),
      ),
    ),
  );
}
