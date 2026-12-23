import 'dart:async';
import 'package:flutter/material.dart';
import '../auth/auth_session.dart';
import '../nutrition/manual_meal_log_page.dart';
import '../nutrition/meal_form_widgets.dart';
import '../nutrition/meal_log_api.dart';
import '../onboarding/onboarding_theme.dart';
import 'food_amount_sheet.dart';
import 'food_analysis_api.dart';
import 'food_analysis_controller.dart';
import 'food_analysis_models.dart';
import 'food_image_picker.dart';
import 'food_search.dart';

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
              : 'Önceki fotoğraf alınamadı. Yeniden seç.',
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
              : 'Fotoğraf seçilemedi. Yeniden dene.',
        );
      }
    } finally {
      if (mounted) setState(() => _picking = false);
    }
  }

  List<FoodItem> _candidates(FoodSelection item) {
    final index = item.suggestionIndex;
    final match = index == null ? null : _controller?.matches?.matches[index];
    // Parts split from a dish keep its index but are not that dish.
    return match == null || match.name != item.name
        ? const []
        : match.candidates;
  }

  Future<void> _choose(
    FoodSelection? original,
    Future<FoodSelection?> Function() ask,
  ) async {
    final c = _controller!;
    if (!c.canEdit) return;
    final updated = await ask();
    if (!mounted || !c.canEdit || updated == null) return;
    _put(original, updated);
  }

  void _put(FoodSelection? original, FoodSelection updated) {
    final c = _controller!;
    String plain(String name) => name.trim().toLowerCase();
    if (c.items.any(
      (item) =>
          item.key != original?.key &&
          (updated.food != null && item.food?.id == updated.food!.id ||
              plain(item.name) == plain(updated.name)),
    )) {
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(
          content: Text(
            '${updated.name} zaten listede. Miktarını artırabilirsin.',
          ),
        ),
      );
      return;
    }
    if (original == null) {
      c.add(updated);
      return;
    }
    final index = c.items.indexWhere((item) => item.key == original.key);
    if (index >= 0) c.replace(index, updated);
  }

  Future<void> _search(FoodSelection? item) => _choose(
    item,
    () => pickFood(
      context,
      _controller!.api,
      replacing: item,
      candidates: item == null ? const [] : _candidates(item),
      allowName: true,
    ),
  );

  Future<void> _amount(FoodSelection item, FoodItem food) => _choose(
    item,
    () => editFoodAmount(
      context,
      _controller!.api,
      item,
      food,
      candidates: _candidates(item),
    ),
  );

  Future<void> _changeImage() async {
    final source = await showMealSheet<FoodImageSource>(
      context,
      Builder(
        builder: (context) => Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          spacing: 10,
          children: [
            Text('Fotoğrafı değiştir', style: OnboardingTheme.heading(24)),
            const Text(
              'Yeni fotoğraf seçersen bu sonuçlar silinir.',
              style: OnboardingTheme.hint,
            ),
            _CameraButton(
              label: 'Yeniden çek',
              onPressed: () => Navigator.pop(context, FoodImageSource.camera),
            ),
            _GalleryButton(
              onPressed: () => Navigator.pop(context, FoodImageSource.gallery),
            ),
            TextButton(
              onPressed: () => Navigator.pop(context),
              child: const Text('Vazgeç'),
            ),
          ],
        ),
      ),
    );
    if (mounted && source != null) await _pick(source);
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
    final visible = c != null && _foreground && c.authorized;
    final result = visible && c.usable;
    return MealFormPage(
      title: 'Fotoğrafla ekle',
      canPop: c?.saving != true,
      footer: result ? _footer(c) : null,
      children: [
        if (c == null)
          const Text('Devam etmek için giriş yap.', style: OnboardingTheme.body)
        else if (!visible)
          const Text(
            'Fotoğraf ve öğün bilgileri gizlendi. Oturumunu kontrol et.',
            style: OnboardingTheme.body,
          )
        else if (result)
          ..._result(c)
        else if (c.image == null)
          ..._start(c)
        else if (c.analysis?.terminal == true)
          ..._unusable(c)
        else if (c.busy || c.analysisId != null)
          ..._waiting(c)
        else
          ..._ready(c),
      ],
    );
  }

  bool get _enabled => _controller!.canEdit && !_picking;

  List<Widget> _sources({required bool again}) => [
    _CameraButton(
      label: again ? 'Yeniden çek' : 'Fotoğraf çek',
      onPressed: _enabled ? () => _pick(FoodImageSource.camera) : null,
    ),
    _GalleryButton(
      onPressed: _enabled ? () => _pick(FoodImageSource.gallery) : null,
    ),
  ];

  Widget _manualLink(String label) => MealLink(
    label,
    onPressed: _controller!.busy || _picking ? null : _manual,
  );

  List<Widget> _start(FoodAnalysisController c) => [
    Center(
      child: Image.asset(
        'assets/limely/maskotlar/limely-maskot-merhaba.png',
        height: 190,
        excludeFromSemantics: true,
      ),
    ),
    const MealHeading(
      'Tabağını göster, gerisine birlikte bakalım.',
      text:
          'Yemekleri tanırız, sen ne kadar yediğini seçersin. Onaylamadan hiçbir şey kaydedilmez.',
      centered: true,
    ),
    if (_imageError != null) MealNotice(_imageError!, error: true),
    ..._sources(again: false),
    const _PrivacyNote(),
    _manualLink('Fotoğrafsız, kendin yaz'),
  ];

  List<Widget> _ready(FoodAnalysisController c) => [
    _Photo(c.image!, height: 320),
    MealHeading(
      c.error == null ? 'Fotoğrafın hazır.' : 'Fotoğraf gönderilemedi.',
      text: c.error == null ? 'Net görünüyorsa yemekleri bulalım.' : null,
      centered: true,
    ),
    if (c.error != null) MealNotice(c.error!, error: true),
    if (_imageError != null) MealNotice(_imageError!, error: true),
    FilledButton(
      onPressed: _enabled ? c.upload : null,
      child: const Text('Yemekleri bul'),
    ),
    OutlinedButton(
      style: mealOutlineStyle(),
      onPressed: _enabled ? _changeImage : null,
      child: const Text('Fotoğrafı değiştir'),
    ),
    const _PrivacyNote(),
    _manualLink('Fotoğrafsız, kendin yaz'),
  ];

  List<Widget> _waiting(FoodAnalysisController c) => [
    _Photo(c.image!, height: 320, scanning: c.error == null),
    MealHeading(
      c.error == null ? 'Tabağına bakıyoruz…' : 'Henüz sonuç alamadık.',
      text: c.error == null ? 'Bu genelde birkaç saniye sürer.' : null,
      centered: true,
    ),
    if (c.error == null)
      ClipRRect(
        borderRadius: BorderRadius.circular(9),
        child: const LinearProgressIndicator(
          minHeight: 12,
          color: OnboardingTheme.lime,
          backgroundColor: OnboardingTheme.border,
          semanticsLabel: 'Fotoğraf inceleniyor',
        ),
      )
    else ...[
      MealNotice(c.error!, error: true),
      FilledButton(
        onPressed: c.busy ? null : c.refresh,
        child: const Text('Yeniden kontrol et'),
      ),
    ],
    _manualLink('Beklemeden kendin yaz'),
  ];

  List<Widget> _unusable(FoodAnalysisController c) {
    final a = c.analysis!;
    final (title, text) = a.status == 'failed'
        ? (
            'Bu fotoğrafa bakamadık.',
            c.error ?? foodFailureMessage(a.errorCode),
          )
        : a.assessment == 'non_food'
        ? (
            'Burada yemek göremedik.',
            'Tabağının göründüğü başka bir fotoğraf seç.',
          )
        : a.quality != 'usable'
        ? (
            'Bu fotoğraf net çıkmamış.',
            'Tabağını yukarıdan ve aydınlık bir yerde çekersen yemekleri daha kolay tanırız.',
          )
        : (
            'Bu fotoğraftan emin olamadık.',
            'Tabağının daha net göründüğü başka bir fotoğraf seç.',
          );
    return [
      _Photo(c.image!, height: 260),
      MealHeading(title, text: text, centered: true),
      if (_imageError != null) MealNotice(_imageError!, error: true),
      ..._sources(again: true),
      _manualLink('Kendin yaz'),
    ];
  }

  List<Widget> _result(FoodAnalysisController c) => [
    if (c.image != null)
      _Photo(c.image!, height: 168, onChange: _enabled ? _changeImage : null),
    if (_picking) const LinearProgressIndicator(),
    if (_imageError != null) MealNotice(_imageError!, error: true),
    const MealHeading(
      'Tabağında bunları gördük',
      text:
          'Miktarı fotoğraftan bilemeyiz. Yediğin kadarını seç, kalorisi hemen gelsin.',
    ),
    if (c.matches == null && c.busy)
      const LinearProgressIndicator(semanticsLabel: 'Yemekler listede aranıyor')
    else
      for (final (index, item) in c.items.indexed) _item(c, index, item),
    OutlinedButton.icon(
      style: mealOutlineStyle(),
      onPressed: _enabled && c.items.length < 100 ? () => _search(null) : null,
      icon: const Icon(Icons.add, size: 22),
      label: const Text('Yemek ekle'),
    ),
    MealDetails(
      type: c.mealType,
      time: c.consumedAt,
      note: _note,
      enabled: _enabled,
      onType: (type) => c.setMetadata(type: type),
      onTime: (time) => c.setMetadata(time: time),
      onNote: (text) => c.setMetadata(text: text),
    ),
    if (!c.confirmationUncertain) _manualLink('Bunun yerine kendin yaz'),
  ];

  List<num?>? _serverValues(FoodAnalysisController c, int index) {
    final row = c.preview?.items.elementAtOrNull(index);
    return row == null
        ? null
        : [
            for (final key in const [
              'caloriesKcal',
              'proteinGrams',
              'carbsGrams',
              'fatGrams',
            ])
              row[key] as num?,
          ];
  }

  Widget _item(FoodAnalysisController c, int index, FoodSelection item) {
    final s = item.suggestionIndex == null
        ? null
        : c.analysis!.suggestions[item.suggestionIndex!];
    final own = s != null && s.name == item.name;
    final hint = !own
        ? null
        : s.alternatives.isNotEmpty
        ? 'Şu da olabilir: ${s.alternatives.map((a) => a.name).join(', ')}'
        : s.uncertainties.isNotEmpty
        ? s.uncertainties.join(' ')
        : null;
    return MealSelectionCard(
      key: ValueKey(item.key),
      selection: item,
      nutrients: _serverValues(c, index),
      candidates: _candidates(item),
      hint: hint,
      onChanged: _enabled ? (value) => _put(item, value) : null,
      onAmount: _enabled ? (food) => _amount(item, food) : null,
      onSearch: _enabled ? () => _search(item) : null,
      onRemove: _enabled ? () => c.remove(c.items.indexOf(item)) : null,
      onSplit: _enabled && own && s.components.isNotEmpty
          ? () => c.split(c.items.indexOf(item))
          : null,
    );
  }

  Widget _footer(FoodAnalysisController c) => MealFooter(
    items: [
      for (final (index, item) in c.items.indexed)
        _serverValues(c, index) ?? item.nutrients,
    ],
    busy: c.saving,
    calculating: c.calculating,
    error: c.error,
    errorAction: c.confirmationUncertain
        ? MealLink(
            'Kaydı kontrol et',
            onPressed: c.busy ? null : c.checkConfirmation,
          )
        : c.preview != null
        ? null
        : MealLink(
            'Yeniden dene',
            onPressed: c.busy || c.calculating
                ? null
                : c.matches == null
                ? c.refresh
                : c.calculate,
          ),
    hint: 'Kaydedince yemekleri ve miktarları onaylamış olursun.',
    onSave: c.canEdit && c.preview != null && !_picking
        ? () {
            c.setConfirmed(true);
            unawaited(c.confirm());
          }
        : null,
  );
}

class _PrivacyNote extends StatelessWidget {
  const _PrivacyNote();

  @override
  Widget build(BuildContext context) => const MealNotice(
    'Fotoğraf incelenmek için Google Gemini’ye gönderilir. Yüzler, belgeler ve kişisel bilgiler görünmesin.',
  );
}

class _CameraButton extends StatelessWidget {
  const _CameraButton({required this.label, required this.onPressed});
  final String label;
  final VoidCallback? onPressed;

  @override
  Widget build(BuildContext context) => FilledButton(
    style: FilledButton.styleFrom(
      backgroundColor: OnboardingTheme.ink,
      foregroundColor: OnboardingTheme.background,
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(17)),
    ),
    onPressed: onPressed,
    child: Row(
      children: [
        Image.asset(
          'assets/limely/ikonlar/beyaz/camera.png',
          width: 26,
          height: 26,
          excludeFromSemantics: true,
        ),
        const SizedBox(width: 12),
        Expanded(child: Text(label)),
      ],
    ),
  );
}

class _GalleryButton extends StatelessWidget {
  const _GalleryButton({required this.onPressed});
  final VoidCallback? onPressed;

  @override
  Widget build(BuildContext context) => OutlinedButton.icon(
    style: mealOutlineStyle(),
    onPressed: onPressed,
    icon: const OnboardingIcon('image', size: 24),
    label: const Text('Galeriden seç'),
  );
}

class _Photo extends StatefulWidget {
  const _Photo(
    this.image, {
    required this.height,
    this.scanning = false,
    this.onChange,
  });
  final FoodImage image;
  final double height;
  final bool scanning;
  final VoidCallback? onChange;
  @override
  State<_Photo> createState() => _PhotoState();
}

class _PhotoState extends State<_Photo> with SingleTickerProviderStateMixin {
  late final _scan = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 2400),
  );

  void _sync() {
    if (widget.scanning && !MediaQuery.disableAnimationsOf(context)) {
      if (!_scan.isAnimating) _scan.repeat(reverse: true);
    } else {
      _scan.stop();
    }
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _sync();
  }

  @override
  void didUpdateWidget(_Photo old) {
    super.didUpdateWidget(old);
    _sync();
  }

  @override
  void dispose() {
    _scan.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => ClipRRect(
    borderRadius: BorderRadius.circular(22),
    child: SizedBox(
      height: widget.height,
      child: Stack(
        fit: StackFit.expand,
        children: [
          Image.memory(
            widget.image.bytes,
            fit: BoxFit.cover,
            cacheWidth: 1600,
            semanticLabel: 'Seçilen yemek fotoğrafı',
            errorBuilder: (_, _, _) => const Center(
              child: Text(
                'Fotoğraf gösterilemiyor.',
                style: OnboardingTheme.hint,
              ),
            ),
          ),
          if (widget.scanning)
            AlignTransition(
              alignment:
                  Tween(
                    begin: Alignment.topCenter,
                    end: Alignment.bottomCenter,
                  ).animate(
                    CurvedAnimation(parent: _scan, curve: Curves.easeInOut),
                  ),
              child: Container(
                height: 60,
                decoration: const BoxDecoration(
                  gradient: LinearGradient(
                    begin: Alignment.topCenter,
                    end: Alignment.bottomCenter,
                    colors: [Color(0x00C9E879), Color(0xAAC9E879)],
                  ),
                  border: Border(
                    bottom: BorderSide(color: OnboardingTheme.lime, width: 3),
                  ),
                ),
              ),
            ),
          if (widget.onChange != null)
            Positioned(
              right: 10,
              bottom: 10,
              child: TextButton.icon(
                style: TextButton.styleFrom(
                  backgroundColor: OnboardingTheme.background,
                  foregroundColor: OnboardingTheme.ink,
                  minimumSize: const Size(48, 46),
                  shape: RoundedRectangleBorder(
                    borderRadius: BorderRadius.circular(13),
                  ),
                ),
                onPressed: widget.onChange,
                icon: const OnboardingIcon('rotate-ccw', size: 17),
                label: const Text('Değiştir'),
              ),
            ),
        ],
      ),
    ),
  );
}
