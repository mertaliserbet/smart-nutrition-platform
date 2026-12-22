import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

import 'onboarding_theme.dart';

/// Animates the approved image itself, without redrawing the character.
class LimelyMascot extends StatefulWidget {
  const LimelyMascot({
    required this.size,
    this.pose = 'merhaba',
    this.animated = false,
    this.halo = false,
    super.key,
  });
  final double size;
  final String pose;
  final bool animated;
  final bool halo;

  @override
  State<LimelyMascot> createState() => _LimelyMascotState();
}

class _LimelyMascotState extends State<LimelyMascot>
    with SingleTickerProviderStateMixin {
  late final _motion = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 3100),
  );
  bool _started = false;
  bool _reduceMotion = false;
  ImageStream? _stream;
  ImageInfo? _picture;
  late final _listener = ImageStreamListener((picture, _) {
    setState(() {
      _picture?.dispose();
      _picture = picture;
    });
  }, onError: (_, _) {});

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _reduceMotion = MediaQuery.disableAnimationsOf(context);
    if (_reduceMotion || !widget.animated) {
      _motion.stop();
      _motion.value = 0;
    } else if (!_started) {
      _started = true;
      _motion.forward();
    }
    _loadPicture();
  }

  @override
  void didUpdateWidget(LimelyMascot oldWidget) {
    super.didUpdateWidget(oldWidget);
    _loadPicture();
  }

  ImageProvider get _provider => ResizeImage(
    AssetImage('assets/limely/maskotlar/limely-maskot-${widget.pose}.png'),
    width:
        (widget.size *
                math.max(2, MediaQuery.devicePixelRatioOf(context)) *
                1.15)
            .ceil(),
  );

  /// The wave bends the decoded picture, so it is needed next to the [Image].
  void _loadPicture() {
    if (!widget.animated) return;
    final stream = _provider.resolve(createLocalImageConfiguration(context));
    if (stream.key == _stream?.key) return;
    _stream?.removeListener(_listener);
    _stream = stream..addListener(_listener);
  }

  @override
  void dispose() {
    _stream?.removeListener(_listener);
    _picture?.dispose();
    _motion.dispose();
    super.dispose();
  }

  void _replay() {
    if (!_reduceMotion && widget.animated) _motion.forward(from: 0);
  }

  @override
  Widget build(BuildContext context) {
    final size = widget.size;
    final image = Image(
      image: _provider,
      width: size,
      height: size,
      filterQuality: FilterQuality.high,
      excludeFromSemantics: true,
    );
    final mascot = SizedBox.square(
      dimension: size,
      child: Stack(
        alignment: Alignment.center,
        clipBehavior: Clip.none,
        children: [
          if (widget.halo) ...[
            Image.asset(
              'assets/limely/dekorlar/maskot-halesi.png',
              width: size,
              height: size,
              excludeFromSemantics: true,
            ),
            Positioned(
              left: size * .025,
              top: size * .08,
              child: Image.asset(
                'assets/limely/dekorlar/iki-cekirdek.png',
                width: 27,
                height: 35,
                excludeFromSemantics: true,
              ),
            ),
          ],
          if (!widget.animated)
            image
          else
            AnimatedBuilder(
              animation: _motion,
              builder: (context, child) {
                final seconds = _motion.value * 3.1;
                final active = _motion.isAnimating && !_reduceMotion;
                final bob = active ? math.sin(seconds * math.pi / 1.5) : 0.0;
                final picture = _picture;
                final wave = active && seconds < 2.2
                    ? math.sin(seconds * 2 * math.pi / .55) * .105
                    : 0.0;
                final blink = active && seconds > 1.22 && seconds < 1.5
                    ? math.sin((seconds - 1.22) / .28 * math.pi)
                    : 0.0;
                return Transform.translate(
                  offset: Offset(0, -5 * bob.abs()),
                  child: Transform.rotate(
                    angle: -.018 * bob,
                    child: Transform.scale(
                      scale: 1.1,
                      child: Stack(
                        children: [
                          if (picture == null || wave.abs() < .0005)
                            child!
                          else
                            CustomPaint(
                              size: Size.square(size),
                              painter: _WavePainter(picture.image, wave),
                            ),
                          if (blink > .05)
                            Positioned.fill(
                              child: CustomPaint(painter: _WinkPainter(blink)),
                            ),
                        ],
                      ),
                    ),
                  ),
                );
              },
              child: image,
            ),
        ],
      ),
    );
    if (!widget.animated) return ExcludeSemantics(child: mascot);
    return Semantics(
      button: true,
      label: 'Limely yeniden el sallasın',
      onTap: _replay,
      child: Tooltip(
        message: 'Karşılamayı yeniden oynat',
        child: InkResponse(
          onTap: _replay,
          excludeFromSemantics: true,
          splashFactory: NoSplash.splashFactory,
          highlightColor: Colors.transparent,
          hoverColor: Colors.transparent,
          radius: size / 2,
          child: mascot,
        ),
      ),
    );
  }
}

/// Bends the arm of the welcome picture from the shoulder, so the body stays
/// still and no seam opens. Positions are fractions of the square picture.
class _WavePainter extends CustomPainter {
  const _WavePainter(this.image, this.angle);
  final ui.Image image;
  final double angle;

  static const _shoulder = Offset(.725, .555);

  /// From the shoulder to the middle of the hand.
  static const _direction = Offset(.793, -.61);

  /// Fine steps where the arm bends; the still rest needs one cell.
  static final _columns = [
    0.0,
    for (var i = 0; i <= 24; i++) .7 + i * .01,
    1.0,
  ];
  static final _rows = [0.0, for (var i = 0; i <= 28; i++) .36 + i * .01, 1.0];

  static final _indices = [
    for (var row = 0; row < _rows.length - 1; row++)
      for (var column = 0; column < _columns.length - 1; column++)
        for (final (down, right) in const [
          (0, 0),
          (0, 1),
          (1, 0),
          (0, 1),
          (1, 1),
          (1, 0),
        ])
          (row + down) * _columns.length + column + right,
  ];

  Offset _bend(Offset point) {
    final arm = point - _shoulder;
    final along = arm.dx * _direction.dx + arm.dy * _direction.dy;
    final turn =
        angle *
        Curves.easeInOut.transform((along / .07).clamp(0, 1)) *
        Curves.easeInOut.transform(((point.dx - .715) / .06).clamp(0, 1));
    final cos = math.cos(turn);
    final sin = math.sin(turn);
    return _shoulder +
        Offset(arm.dx * cos - arm.dy * sin, arm.dx * sin + arm.dy * cos);
  }

  @override
  void paint(Canvas canvas, Size size) {
    final points = [
      for (final y in _rows)
        for (final x in _columns) Offset(x, y),
    ];
    final vertices = ui.Vertices(
      ui.VertexMode.triangles,
      [
        for (final point in points)
          // The outer edge stays put; only the area around the arm moves.
          if (point.dx == 1 || point.dy == 0)
            point.scale(size.width, size.height)
          else
            _bend(point).scale(size.width, size.height),
      ],
      textureCoordinates: [
        for (final point in points)
          point.scale(image.width.toDouble(), image.height.toDouble()),
      ],
      indices: _indices,
    );
    final shader = ImageShader(
      image,
      TileMode.clamp,
      TileMode.clamp,
      Matrix4.identity().storage,
      filterQuality: FilterQuality.high,
    );
    canvas.drawVertices(vertices, BlendMode.srcOver, Paint()..shader = shader);
    vertices.dispose();
    shader.dispose();
  }

  @override
  bool shouldRepaint(_WavePainter oldDelegate) =>
      oldDelegate.angle != angle || oldDelegate.image != image;
}

class _WinkPainter extends CustomPainter {
  const _WinkPainter(this.amount);
  final double amount;

  @override
  void paint(Canvas canvas, Size size) {
    final eye = Offset(size.width * .561, size.height * .5285);
    canvas.drawOval(
      Rect.fromCenter(
        center: eye,
        width: size.width * .046,
        height: size.height * .058,
      ),
      Paint()..color = const Color(0xFF88B975),
    );
    final halfWidth = size.width * .01;
    final lift = size.height * .008 * amount;
    canvas.drawPath(
      Path()
        ..moveTo(eye.dx - halfWidth, eye.dy + lift / 2)
        ..quadraticBezierTo(
          eye.dx,
          eye.dy - lift,
          eye.dx + halfWidth,
          eye.dy + lift / 2,
        ),
      Paint()
        ..color = OnboardingTheme.ink
        ..style = PaintingStyle.stroke
        ..strokeWidth = size.width * .008
        ..strokeCap = StrokeCap.round,
    );
  }

  @override
  bool shouldRepaint(_WinkPainter oldDelegate) => oldDelegate.amount != amount;
}
