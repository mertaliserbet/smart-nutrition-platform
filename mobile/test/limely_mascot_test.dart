import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/features/onboarding/limely_mascot.dart';

void main() {
  testWidgets('the waving arm stays in one piece', (tester) async {
    final boundary = GlobalKey();
    await tester.pumpWidget(
      MaterialApp(
        home: Material(
          type: MaterialType.transparency,
          child: Center(
            child: RepaintBoundary(
              key: boundary,
              child: const LimelyMascot(size: 400, animated: true),
            ),
          ),
        ),
      ),
    );
    await tester.runAsync(() async {
      final image = find.byType(Image);
      await precacheImage(
        tester.widget<Image>(image).image,
        tester.element(image),
      );
      // Asset decoding needs real time outside the fake test clock.
      await Future<void>.delayed(const Duration(milliseconds: 300));
    });
    await tester.pump();

    final hands = <int>{};
    // One full wave, up and down.
    for (var frame = 0; frame < 9; frame++) {
      await tester.pump(const Duration(milliseconds: 69));
      final pixels = await tester.runAsync(() async {
        final render =
            boundary.currentContext!.findRenderObject()!
                as RenderRepaintBoundary;
        final image = await render.toImage();
        final data = await image.toByteData();
        image.dispose();
        return data!;
      });
      // Columns between the body and the motion lines cross only the arm.
      for (var x = 308; x <= 324; x += 4) {
        var pieces = 0;
        var inside = false;
        for (var y = 170; y < 275; y++) {
          final solid = pixels!.getUint8((y * 400 + x) * 4 + 3) > 127;
          if (solid && !inside) {
            pieces++;
            if (x == 324) hands.add(y);
          }
          inside = solid;
        }
        expect(pieces, 1, reason: 'frame $frame, column $x');
      }
    }
    expect(hands.length, greaterThan(3), reason: 'the hand must move');
  });
}
