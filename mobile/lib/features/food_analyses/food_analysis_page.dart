import 'dart:async';
import 'package:flutter/material.dart';
import '../../core/theme/app_tokens.dart';
import '../auth/auth_session.dart';
import '../nutrition/manual_meal_log_page.dart';
import '../nutrition/meal_log_api.dart';
import 'food_analysis_api.dart';
import 'food_analysis_controller.dart';
import 'food_analysis_models.dart';
import 'food_image_picker.dart';
import 'food_selection_editor.dart';

class FoodAnalysisPage extends StatefulWidget {
  const FoodAnalysisPage({
    this.api,
    this.mealApi,
    this.picker,
    this.controller,
    super.key,
  });
  final FoodAnalysisApi? api;
  final MealLogApi? mealApi;
  final FoodImagePicker? picker;
  final FoodAnalysisController? controller;
  @override
  State<FoodAnalysisPage> createState() => _FoodAnalysisPageState();
}

class _FoodAnalysisPageState extends State<FoodAnalysisPage>
    with WidgetsBindingObserver {
  FoodAnalysisController? _controller;
  late final FoodImagePicker _picker = widget.picker ?? FoodImagePicker();
  final _note = TextEditingController();
  bool _picking = false, _foreground = true, _returned = false;
  String? _imageError;
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final session =
        AuthSessionScope.maybeOf(context) ??
        widget.api?.session ??
        widget.mealApi?.session ??
        widget.controller?.session;
    if (_controller == null && session != null) {
      _controller =
          widget.controller ??
          FoodAnalysisController(
            widget.api ?? FoodAnalysisApi(session),
            widget.mealApi ?? MealLogApi(session),
          );
      _controller!.addListener(_changed);
      unawaited(_recover());
    }
    _updateActive();
  }

  void _updateActive() {
    final route = ModalRoute.of(context);
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) {
        _controller?.setActive(_foreground && route?.isCurrent != false);
      }
    });
  }

  void _changed() {
    if (!mounted) return;
    final c = _controller!;
    if (!c.authorized && !c.authenticationPaused) _note.clear();
    setState(() {});
    if (c.saved != null &&
        c.authorized &&
        !_returned &&
        _foreground &&
        ModalRoute.of(context)?.isCurrent == true) {
      _returned = true;
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted) Navigator.pop(context, true);
      });
    }
  }

  Future<void> _recover() async {
    try {
      final value = await _picker.recover();
      if (mounted &&
          value != null &&
          _controller?.authorized == true &&
          _controller?.image == null) {
        _controller!.setImage(value);
      }
    } catch (e) {
      if (mounted) {
        setState(
          () => _imageError = e is FoodImageException
              ? e.message
              : 'Önceki fotoğraf alınamadı. Yeniden seçin.',
        );
      }
    }
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    if (mounted) {
      _updateActive();
      setState(() {});
      if (_foreground) _changed();
    }
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _controller?.removeListener(_changed);
    _controller?.dispose();
    _note.dispose();
    super.dispose();
  }

  Future<void> _pick(FoodImageSource source) async {
    final c = _controller;
    if (c == null || !c.canEdit || _picking) return;
    final owner = c.owner;
    setState(() {
      _picking = true;
      _imageError = null;
    });
    try {
      final value = await _picker.pick(source);
      if (mounted && c.authorized && c.owner == owner && value != null) {
        c.setImage(value);
      }
    } catch (e) {
      if (mounted && c.authorized) {
        setState(
          () => _imageError = e is FoodImageException
              ? e.message
              : 'Fotoğraf seçilemedi. Yeniden deneyin.',
        );
      }
    } finally {
      if (mounted) setState(() => _picking = false);
    }
  }

  Future<void> _edit(int? index) async {
    final c = _controller!;
    if (!c.canEdit) return;
    final original = index == null ? FoodSelection(name: '') : c.items[index];
    final candidates = original.suggestionIndex == null
        ? const <FoodItem>[]
        : c.matches?.matches[original.suggestionIndex!].candidates ??
              const <FoodItem>[];
    final updated = await editFoodSelection(
      context,
      c.api,
      original,
      candidates: candidates,
    );
    if (!mounted || !c.canEdit || updated == null) return;
    if (index == null) {
      c.add(updated);
    } else if (index < c.items.length && c.items[index].key == original.key) {
      c.replace(index, updated);
    }
  }

  Future<void> _date() async {
    final c = _controller!;
    final date = await showDatePicker(
      context: context,
      initialDate: c.consumedAt,
      firstDate: DateTime(1900),
      lastDate: DateTime(2100),
    );
    if (!mounted || date == null || !c.canEdit) return;
    c.setMetadata(
      time: DateTime(
        date.year,
        date.month,
        date.day,
        c.consumedAt.hour,
        c.consumedAt.minute,
      ),
    );
  }

  Future<void> _time() async {
    final c = _controller!;
    final time = await showTimePicker(
      context: context,
      initialTime: TimeOfDay.fromDateTime(c.consumedAt),
    );
    if (!mounted || time == null || !c.canEdit) return;
    final d = c.consumedAt;
    c.setMetadata(
      time: DateTime(d.year, d.month, d.day, time.hour, time.minute),
    );
  }

  Future<void> _manual() async {
    final saved = await Navigator.of(context).push<bool>(
      MaterialPageRoute(
        builder: (_) => ManualMealLogPage(api: _controller?.meals),
      ),
    );
    if (mounted && saved == true && _controller?.authorized == true) {
      Navigator.pop(context, true);
    }
  }

  @override
  Widget build(BuildContext context) {
    // Depend on isCurrent so polling pauses while a picker/editor route covers this page.
    ModalRoute.isCurrentOf(context);
    _updateActive();
    final c = _controller;
    final colors = Theme.of(context).colorScheme;
    final enabled = c?.canEdit == true && !_picking;
    return PopScope(
      canPop: c?.saving != true,
      child: Scaffold(
        appBar: AppBar(title: const Text('Fotoğrafla öğün ekle')),
        body: c == null
            ? const Center(child: Text('Devam etmek için giriş yapın.'))
            : !_foreground || !c.authorized
            ? const Center(
                child: Text(
                  'Fotoğraf ve öğün bilgileri gizlendi. Oturumunuzu kontrol edin.',
                ),
              )
            : Center(
                child: ConstrainedBox(
                  constraints: const BoxConstraints(
                    maxWidth: AppTokens.contentMaxWidth,
                  ),
                  child: ListView(
                    padding: const EdgeInsets.all(16),
                    children: [
                      const Text(
                        'Yalnız yemek fotoğrafı seçin. Kişi, belge veya kişisel bilgi içeren görselleri göndermeyin. Fotoğraf, analiz için backend üzerinden Google Gemini’ye iletilir.',
                      ),
                      const SizedBox(height: 16),
                      if (c.image != null && c.authorized)
                        ClipRRect(
                          borderRadius: BorderRadius.circular(16),
                          child: Image.memory(
                            c.image!.bytes,
                            height: 210,
                            fit: BoxFit.contain,
                            cacheWidth: 1600,
                            semanticLabel: 'Seçilen yemek fotoğrafı',
                            errorBuilder: (_, e, s) =>
                                const Text('Fotoğraf önizlenemiyor.'),
                          ),
                        ),
                      Wrap(
                        spacing: 12,
                        children: [
                          OutlinedButton.icon(
                            onPressed: enabled
                                ? () => _pick(FoodImageSource.camera)
                                : null,
                            icon: const Icon(Icons.camera_alt_outlined),
                            label: Text(
                              c.image == null ? 'Fotoğraf çek' : 'Yeniden çek',
                            ),
                          ),
                          OutlinedButton.icon(
                            onPressed: enabled
                                ? () => _pick(FoodImageSource.gallery)
                                : null,
                            icon: const Icon(Icons.photo_library_outlined),
                            label: Text(
                              c.image == null
                                  ? 'Galeriden seç'
                                  : 'Fotoğrafı değiştir',
                            ),
                          ),
                        ],
                      ),
                      if (_picking) const LinearProgressIndicator(),
                      if (_imageError != null)
                        Text(
                          _imageError!,
                          style: TextStyle(color: colors.error),
                        ),
                      if (c.image != null && c.analysisId == null) ...[
                        const Text(
                          'Göndermeden önce fotoğrafı kontrol edin. Analiz sonucu otomatik öğün oluşturmaz.',
                        ),
                        FilledButton(
                          onPressed: enabled ? c.upload : null,
                          child: Text(
                            c.busy ? 'Yükleniyor…' : 'Fotoğrafı analize gönder',
                          ),
                        ),
                      ],
                      if (c.busy)
                        const Padding(
                          padding: EdgeInsets.symmetric(vertical: 12),
                          child: LinearProgressIndicator(),
                        ),
                      if (c.analysisId != null &&
                          c.analysis?.terminal != true) ...[
                        Text(
                          c.analysis?.status == 'processing'
                              ? 'Yemekler analiz ediliyor…'
                              : 'Analiz sırada bekliyor…',
                          semanticsLabel: 'Analiz devam ediyor',
                        ),
                      ],
                      if (c.error != null)
                        Padding(
                          padding: const EdgeInsets.symmetric(vertical: 12),
                          child: Text(
                            c.error!,
                            style: TextStyle(color: colors.error),
                          ),
                        ),
                      if (c.analysisId != null &&
                          !c.busy &&
                          c.error != null &&
                          !c.confirmationUncertain)
                        OutlinedButton(
                          onPressed: c.refresh,
                          child: const Text('Analiz durumunu kontrol et'),
                        ),
                      if (c.analysis?.status == 'completed' && !c.usable)
                        Text(
                          c.analysis!.assessment == 'non_food'
                              ? 'Bu görselde yemek bulunamadı. Başka bir yemek fotoğrafı seçin.'
                              : c.analysis!.quality != 'usable'
                              ? 'Görüntü kalitesi analiz için yeterli değil. Daha net ve aydınlık bir fotoğraf çekin.'
                              : 'Görselin yemek içerdiği doğrulanamadı. Başka bir fotoğraf seçin.',
                        ),
                      if (c.analysis != null) ...[
                        for (final limitation in c.analysis!.limitations)
                          Padding(
                            padding: const EdgeInsets.only(top: 6),
                            child: Text(limitation),
                          ),
                        if (c.analysis!.warnings.contains(
                          'unverified_portion_estimate_discarded',
                        ))
                          const Text(
                            'Modelin doğrulanmamış miktar tahmini kullanılmadı.',
                          ),
                      ],
                      if (c.usable) ...[
                        const SizedBox(height: 20),
                        Text(
                          'Yemekleri kontrol edin',
                          style: Theme.of(context).textTheme.titleLarge,
                        ),
                        const Text(
                          'Gramaj fotoğraftan doğrulanamaz. Katalog eşleşmesini ve bildiğiniz miktarı seçin; bilinmeyenleri boş bırakabilirsiniz.',
                        ),
                        for (final e in c.items.indexed)
                          _item(c, e.$1, e.$2, enabled),
                        OutlinedButton.icon(
                          onPressed: enabled && c.items.length < 100
                              ? () => _edit(null)
                              : null,
                          icon: const Icon(Icons.add),
                          label: const Text('Yemek ekle'),
                        ),
                        const SizedBox(height: 16),
                        DropdownButtonFormField<String>(
                          initialValue: c.mealType,
                          decoration: const InputDecoration(
                            labelText: 'Öğün türü',
                          ),
                          items: mealTypeLabels.entries
                              .map(
                                (e) => DropdownMenuItem(
                                  value: e.key,
                                  child: Text(e.value),
                                ),
                              )
                              .toList(),
                          onChanged: enabled
                              ? (v) => c.setMetadata(type: v)
                              : null,
                        ),
                        Wrap(
                          spacing: 8,
                          children: [
                            TextButton.icon(
                              onPressed: enabled ? _date : null,
                              icon: const Icon(Icons.calendar_today),
                              label: Text(
                                '${c.consumedAt.day}.${c.consumedAt.month}.${c.consumedAt.year}',
                              ),
                            ),
                            TextButton.icon(
                              onPressed: enabled ? _time : null,
                              icon: const Icon(Icons.schedule),
                              label: Text(
                                TimeOfDay.fromDateTime(
                                  c.consumedAt,
                                ).format(context),
                              ),
                            ),
                          ],
                        ),
                        TextField(
                          controller: _note,
                          enabled: enabled,
                          maxLength: 2000,
                          maxLines: 2,
                          decoration: const InputDecoration(
                            labelText: 'Not (isteğe bağlı)',
                          ),
                          onChanged: (v) => c.setMetadata(text: v),
                        ),
                        FilledButton.tonal(
                          onPressed:
                              enabled &&
                                  c.items.isNotEmpty &&
                                  c.items.every((v) => v.valid)
                              ? c.calculate
                              : null,
                          child: const Text('Besin değerlerini hesapla'),
                        ),
                        if (c.preview != null) ...[
                          const SizedBox(height: 16),
                          _preview(c.preview!),
                          CheckboxListTile(
                            contentPadding: EdgeInsets.zero,
                            value: c.confirmed,
                            onChanged: enabled
                                ? (v) => c.setConfirmed(v ?? false)
                                : null,
                            title: const Text(
                              'Yemekleri, katalog seçimlerini ve miktarları kontrol ettim. Bu öğünün kaydedilmesini onaylıyorum.',
                            ),
                          ),
                          FilledButton(
                            onPressed: c.canConfirm ? c.confirm : null,
                            child: const Text('Onayla ve öğünü kaydet'),
                          ),
                        ],
                      ],
                      if (c.confirmationUncertain)
                        OutlinedButton(
                          onPressed: c.busy ? null : c.checkConfirmation,
                          child: const Text('Kaydı kontrol et'),
                        ),
                      const SizedBox(height: 12),
                      TextButton(
                        onPressed: c.busy || _picking || c.confirmationUncertain
                            ? null
                            : _manual,
                        child: const Text('Manuel öğün ekle'),
                      ),
                    ],
                  ),
                ),
              ),
      ),
    );
  }

  Widget _item(
    FoodAnalysisController c,
    int index,
    FoodSelection item,
    bool enabled,
  ) {
    final s = item.suggestionIndex == null
        ? null
        : c.analysis!.suggestions[item.suggestionIndex!];
    final match = item.suggestionIndex == null
        ? null
        : c.matches?.matches[item.suggestionIndex!];
    return Card(
      key: ValueKey(item.key),
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(
              item.name.isEmpty ? 'Bileşen adını girin' : item.name,
              style: Theme.of(context).textTheme.titleMedium,
            ),
            if (s != null) Text('Tanınan: ${s.name}'),
            Text(
              item.food == null
                  ? 'Katalog seçilmedi'
                  : 'Katalog: ${item.food!.name}',
            ),
            Text(switch (match?.status) {
              'exact' => 'Tek katalog adayı',
              'ambiguous' => 'Birden fazla olası eşleşme; seçim yapın',
              'unmatched' => 'Katalog eşleşmesi bulunamadı',
              _ => 'Katalog adayları henüz alınmadı',
            }),
            Text(
              item.portion != null
                  ? '${item.portion!.label} × ${item.portionAmount}'
                  : item.grams == null
                  ? 'Miktar: Bilinmiyor'
                  : 'Doğruladığınız miktar: ${foodValue(item.grams)}',
            ),
            if (s != null) ...[
              for (final a in s.alternatives)
                Text('Alternatif: ${a.name} — ${a.reason}'),
              for (final u in s.uncertainties) Text('Belirsizlik: $u'),
            ],
            Wrap(
              spacing: 8,
              children: [
                TextButton.icon(
                  onPressed: enabled ? () => _edit(index) : null,
                  icon: const Icon(Icons.edit_outlined),
                  label: const Text('Besin / miktar düzenle'),
                ),
                TextButton(
                  onPressed: enabled ? () => c.remove(index) : null,
                  child: const Text('Çıkar'),
                ),
                if (s != null && s.components.isNotEmpty)
                  TextButton(
                    onPressed: enabled ? () => c.split(index) : null,
                    child: const Text('Bileşenlerine ayır'),
                  ),
              ],
            ),
          ],
        ),
      ),
    );
  }

  Widget _preview(FoodPreview p) {
    const labels = ['Kalori', 'Protein', 'Karbonhidrat', 'Yağ'];
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(
              'Sunucu hesaplaması',
              style: Theme.of(context).textTheme.titleMedium,
            ),
            if (p.partial)
              const Text(
                'Kısmi toplam: bilinmeyen değerler toplama dahil değil. Bu öğünün tam besin değeri değildir.',
              ),
            for (final e in p.totals.indexed)
              Text(
                '${labels[e.$1]}: ${e.$2.missing == p.items.length ? 'Bilinmiyor' : foodValue(e.$2.known, unit: e.$1 == 0 ? 'kcal' : 'g')}${e.$2.missing > 0 ? ' (${e.$2.missing} kalemde bilinmiyor)' : ''}',
              ),
            for (final item in p.items)
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: Text(
                  '${item['displayName']}: ${foodValue(item['caloriesKcal'] as num?, unit: 'kcal')} · Protein ${foodValue(item['proteinGrams'] as num?)} · Karbonhidrat ${foodValue(item['carbsGrams'] as num?)} · Yağ ${foodValue(item['fatGrams'] as num?)}',
                ),
              ),
          ],
        ),
      ),
    );
  }
}
