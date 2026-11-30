import 'package:flutter/material.dart';
import '../food_analyses/food_analysis_page.dart';
import 'manual_meal_log_page.dart';
import 'meal_log_api.dart';

Future<bool?> openMealEntry(
  BuildContext context, {
  MealLogApi? api,
  bool? usePhoto,
}) async {
  final photo =
      usePhoto ??
      await showModalBottomSheet<bool>(
        context: context,
        useSafeArea: true,
        builder: (context) => Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            const Padding(
              padding: EdgeInsets.all(16),
              child: Text('Öğün ekle'),
            ),
            ListTile(
              leading: const Icon(Icons.edit_note),
              title: const Text('Manuel öğün ekle'),
              subtitle: const Text(
                'Yemek ve besin bilgilerini kendiniz girin.',
              ),
              onTap: () => Navigator.pop(context, false),
            ),
            ListTile(
              leading: const Icon(Icons.add_a_photo_outlined),
              title: const Text('Fotoğrafla analiz et'),
              subtitle: const Text(
                'Kamera veya galeriden seçin, sonucu kontrol edip onaylayın.',
              ),
              onTap: () => Navigator.pop(context, true),
            ),
          ],
        ),
      );
  if (!context.mounted || photo == null) return null;
  return Navigator.of(context).push<bool>(
    MaterialPageRoute(
      builder: (_) =>
          photo ? FoodAnalysisPage(mealApi: api) : ManualMealLogPage(api: api),
    ),
  );
}
