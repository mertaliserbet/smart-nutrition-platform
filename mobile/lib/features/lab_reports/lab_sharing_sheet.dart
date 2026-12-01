import 'dart:async';
import 'package:flutter/material.dart';
import '../../core/theme/app_tokens.dart';
import '../dietitians/dietitian_api.dart';
import 'lab_report_models.dart';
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
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    c.addListener(_changed);
    unawaited(c.load());
  }

  void _changed() {
    if (mounted) setState(() {});
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    c.setForeground(_foreground);
    if (_foreground && !c.busy) unawaited(c.load());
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
    if (mounted && yes == true && c.available) await action();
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
                'Tahlil paylaşım onayı',
                style: Theme.of(context).textTheme.titleLarge,
              ),
              if (!_foreground || !c.authorized)
                const Text(
                  'Paylaşım bilgileri gizlendi. Oturumunuzu kontrol edin.',
                )
              else ...[
                const Text(
                  'Açık onay, tahlil kategorisi izni ve belge paylaşımı ayrı seçimlerdir. Yükleme bunları kendiliğinden açmaz.',
                ),
                Text(
                  c.activeRelationship
                      ? 'Diyetisyen bağlantısı aktif.'
                      : 'Bu ilişki aktif değil. Yeni paylaşım açılamaz; mevcut izin ve onay geri çekilebilir.',
                ),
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
                TextButton.icon(
                  onPressed: c.busy ? null : c.load,
                  icon: const Icon(Icons.refresh),
                  label: const Text('Paylaşım durumunu yenile'),
                ),
                if (c.ready) ...[
                  Text(c.accessLabel),
                  const Divider(),
                  Text(
                    '1. Tahlile özel açık onay',
                    style: Theme.of(context).textTheme.titleMedium,
                  ),
                  if (c.consent != null) ...[
                    const Text(
                      'Geri çekilmemiş onay kaydı mevcut. Bu kayıt tek başına belge erişimi vermez.',
                    ),
                    Text('Onay sürümü: ${c.consent!.policyVersion}'),
                    OutlinedButton(
                      onPressed: c.available
                          ? () => _confirm(
                              'Açık onayı geri çek',
                              'Seçili onay kaydı geri çekilecek. Bu onaya bağlı tahlil kategorisi izni sunucuda kapatılır. Diğer kategoriler etkilenmez.',
                              c.withdrawConsent,
                            )
                          : null,
                      child: const Text('Açık onayı geri çek'),
                    ),
                  ],
                  if (c.manualConsent == null &&
                      LabConsentPolicy.syntheticTestsEnabled) ...[
                    const Text(
                      'Yeni onay, bu ilişkideki diyetisyenin sizin adınıza manuel tahlil raporu oluşturmasını ve incelemesini de kapsar. Eski onay bu yetkiyi vermez. Yeni kabul kategori iznini otomatik değiştirmez.',
                    ),
                    const Text(
                      'YALNIZ SENTETİK TEST — gerçek sağlık verisi kullanmayın. Bu bir hukuki onay metni değildir.',
                    ),
                    const Text(LabConsentPolicy.syntheticText),
                    CheckboxListTile(
                      contentPadding: EdgeInsets.zero,
                      value: c.policyReviewed,
                      onChanged: c.available && c.activeRelationship
                          ? (v) => c.reviewPolicy(v ?? false)
                          : null,
                      title: const Text(
                        'Sentetik test onay metnini okudum ve yalnız test verisiyle bu ilişki için onay veriyorum.',
                      ),
                    ),
                    FilledButton(
                      onPressed: c.canCreateConsent ? c.createConsent : null,
                      child: const Text('Test açık onayını kaydet'),
                    ),
                  ] else if (c.consent == null)
                    const Text(
                      'Yayımlanmış açık onay metni henüz sunulmuyor. Yeni onay verilemiyor.',
                    ),
                  if (c.consents.isNotEmpty)
                    ExpansionTile(
                      title: const Text('Açık onay kayıtları'),
                      children: [
                        for (final record in c.consents)
                          ListTile(
                            title: Text(
                              '${record.policyVersion} · ${record.recordedAt.toLocal().day}.${record.recordedAt.toLocal().month}.${record.recordedAt.toLocal().year}',
                            ),
                            subtitle: Text(
                              record.active
                                  ? 'Geri çekilmemiş onay'
                                  : record.withdrawnAt != null
                                  ? 'Geri çekilmiş onay'
                                  : 'Onay verilmemiş',
                            ),
                            trailing:
                                record.active && record.id != c.consent?.id
                                ? IconButton(
                                    tooltip: 'Bu onayı geri çek',
                                    icon: const Icon(Icons.undo),
                                    onPressed: c.available
                                        ? () => _confirm(
                                            'Açık onayı geri çek',
                                            'Seçili onay ve ona bağlı erişim geri çekilecek.',
                                            () => c.withdrawConsent(
                                              consentId: record.id,
                                            ),
                                          )
                                        : null,
                                  )
                                : null,
                          ),
                      ],
                    ),
                  const SizedBox(height: 16),
                  Text(
                    '2. Bağımsız tahlil kategorisi izni',
                    style: Theme.of(context).textTheme.titleMedium,
                  ),
                  Text(
                    c.permission?.isGranted == true
                        ? 'Tahlil kategorisi izni açık.'
                        : 'Tahlil kategorisi izni kapalı.',
                  ),
                  if (c.permission?.isGranted == true)
                    OutlinedButton(
                      onPressed: c.available
                          ? () => _confirm(
                              'Tahlil iznini geri al',
                              'Diyetisyenin tahlillere yeni erişimi kapatılacak. Diğer paylaşım izinleri değişmez.',
                              c.revokePermission,
                            )
                          : null,
                      child: const Text('Tahlil iznini geri al'),
                    )
                  else
                    FilledButton.tonal(
                      onPressed: c.canGrantPermission
                          ? () => _confirm(
                              'Tahlil kategorisine izin ver',
                              'Bu aktif ilişkide tahlil kategorisi izni açılacak. Her belge ayrıca seçilmelidir.',
                              c.grantPermission,
                            )
                          : null,
                      child: const Text('Tahlil kategorisine izin ver'),
                    ),
                  if (c.permission?.isGranted == true && c.canGrantPermission)
                    FilledButton.tonal(
                      onPressed: () => _confirm(
                        'Yeni onayı kategoriye bağla',
                        'Mevcut tahlil kategorisi izni yeni kabul ettiğiniz manuel kayıt amacını içeren onaya bağlanacak. Başka kategori veya rapor seçimi değişmez.',
                        c.grantPermission,
                      ),
                      child: const Text('Yeni onayı kategoriye bağla'),
                    ),
                  if (c.reportId != null) ...[
                    const SizedBox(height: 16),
                    Text(
                      '3. Bu belgenin paylaşımı',
                      style: Theme.of(context).textTheme.titleMedium,
                    ),
                    Text(
                      c.share?.granted == true
                          ? 'Bu belge için paylaşım seçimi açık. Erişim için aktif ilişki, kategori izni ve geçerli onay da gerekir.'
                          : 'Bu belge için paylaşım kapalı.',
                    ),
                    if (c.report?.document?.status != 'clean')
                      const Text(
                        'Belge güvenlik kontrolünden geçmeden paylaşılamaz.',
                      ),
                    if (c.share?.granted == true)
                      OutlinedButton(
                        onPressed: c.available
                            ? () => _confirm(
                                'Belge paylaşımını kapat',
                                'Yalnız bu belgenin bu ilişkiye paylaşımı kapatılacak.',
                                () => c.setDocumentSharing(false),
                              )
                            : null,
                        child: const Text('Belge paylaşımını kapat'),
                      )
                    else ...[
                      CheckboxListTile(
                        contentPadding: EdgeInsets.zero,
                        value: c.documentReviewed,
                        onChanged:
                            c.available &&
                                c.activeRelationship &&
                                c.report?.document?.status == 'clean'
                            ? (v) => c.reviewDocument(v ?? false)
                            : null,
                        title: const Text(
                          'Bu belgenin aktif diyetisyenimle paylaşılmasını istiyorum.',
                        ),
                      ),
                      FilledButton(
                        onPressed: c.canShare
                            ? () => c.setDocumentSharing(true)
                            : null,
                        child: const Text('Bu belgeyi paylaş'),
                      ),
                    ],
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
