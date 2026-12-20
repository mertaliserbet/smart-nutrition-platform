enum IntroGoal {
  lose('Kilo vermek', 'body-scale'),
  gain('Kilo almak', 'dumbbell'),
  maintain('Kilomu korumak', 'shield-check'),
  balanced('Daha dengeli beslenmek', 'salad');

  const IntroGoal(this.label, this.icon);
  final String label;
  final String icon;
}

enum IntroActivity {
  sitting('Çoğunlukla oturarak', 'armchair', 1.2),
  moderate('Biraz hareketli', 'walk', 1.375),
  active('Çok hareketli', 'run', 1.55);

  const IntroActivity(this.label, this.icon, this.factor);
  final String label;
  final String icon;
  final double factor;
}

enum IntroSex {
  female('Kadın', -161),
  male('Erkek', 5),
  // Midpoint of the two published constants.
  unspecified('Belirtmek istemiyorum', -78);

  const IntroSex(this.label, this.constant);
  final String label;
  final int constant;
}

/// An editable starting estimate, not a clinical recommendation.
class StarterSuggestion {
  const StarterSuggestion({
    required this.caloriesKcal,
    required this.waterMl,
    this.note,
  });

  /// Mifflin–St Jeor resting energy × activity, adjusted moderately for the
  /// goal. Nobody below a healthy weight is given an energy deficit.
  factory StarterSuggestion.calculate({
    required IntroGoal goal,
    required IntroActivity activity,
    required IntroSex sex,
    required int age,
    required int heightCm,
    required double weightKg,
  }) {
    final heightM = heightCm / 100;
    final underweight = weightKg / (heightM * heightM) < 18.5;
    final deficitSkipped = goal == IntroGoal.lose && underweight;
    final resting = 10 * weightKg + 6.25 * heightCm - 5 * age + sex.constant;
    final adjustment = switch (goal) {
      IntroGoal.lose => deficitSkipped ? 1.0 : 0.85,
      IntroGoal.gain => 1.1,
      _ => 1.0,
    };
    final minimum = sex == IntroSex.male ? 1500 : 1200;
    final estimate = resting * activity.factor * adjustment;
    final calories = (estimate / 50).round() * 50;
    final water = (weightKg * 35 / 100).round() * 100;
    return StarterSuggestion(
      caloriesKcal: calories < minimum ? minimum : calories,
      waterMl: water.clamp(1500, 3500),
      note: deficitSkipped
          ? 'Kilon boyuna göre düşük göründüğü için kilo verdiren bir hedef '
                'önermedik.'
          : goal == IntroGoal.lose && calories < minimum
          ? 'Hesap güvenli alt sınırın altında kaldığı için öneriyi yükselttik. '
                'Kilo vermek için bir uzmana danış.'
          : null,
    );
  }

  final int caloriesKcal;
  final int waterMl;

  /// Why the suggestion does not follow a weight-loss goal as expected.
  final String? note;

  String get caloriesText {
    final digits = '$caloriesKcal';
    final split = digits.length - 3;
    return '${digits.substring(0, split)}.${digits.substring(split)} kcal';
  }

  String get waterText {
    final liters = (waterMl / 1000).toStringAsFixed(1);
    return '${liters.replaceAll('.0', '').replaceAll('.', ',')} L';
  }
}
