import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/network/json_api.dart';

void main() {
  const keys = ['id', 'note'];

  test('returns the object when every expected key is present', () {
    final value = <String, dynamic>{'id': 'a', 'note': null};
    expect(jsonObjectWithKeys(value, keys), same(value));
  });

  test('ignores fields added later by the backend', () {
    final value = <String, dynamic>{'id': 'a', 'note': null, 'newField': 1};
    expect(jsonObjectWithKeys(value, keys), same(value));
  });

  test('still rejects a missing expected key, even a nullable one', () {
    expect(jsonObjectWithKeys(<String, dynamic>{'id': 'a'}, keys), isNull);
  });

  test('rejects a named sensitive field even though others are ignored', () {
    final value = <String, dynamic>{'id': 'a', 'note': null, 'results': []};
    expect(
      jsonObjectWithKeys(value, keys, forbidden: const ['results']),
      isNull,
    );
    expect(
      jsonObjectWithKeys(
        <String, dynamic>{'id': 'a', 'note': null, 'other': 1},
        keys,
        forbidden: const ['results'],
      ),
      isNotNull,
    );
  });

  test('rejects values that are not JSON objects', () {
    expect(jsonObjectWithKeys(null, keys), isNull);
    expect(jsonObjectWithKeys(const ['id', 'note'], keys), isNull);
    expect(jsonObjectWithKeys(<Object, Object>{1: 'a'}, keys), isNull);
  });
}
