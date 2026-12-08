import 'package:material_ui/material_ui.dart';

/// Màu lấy theo bản web (wwwroot/css/site.css).
abstract final class AppColors {
  static const accent = Color(0xFF1D5FD1);
  static const accentDark = Color(0xFF174CA8);
  static const accentSoft = Color(0xFFE3ECFA);
  static const navy = Color(0xFF10213D);
  static const background = Color(0xFFF3F5F9);
  static const border = Color(0xFFE4E7EF);
  static const text = Color(0xFF1B2434);
  static const muted = Color(0xFF6B7386);
  static const danger = Color(0xFFD93A3A);
  static const warning = Color(0xFFD97706);
  static const success = Color(0xFF168A55);

  static const header = LinearGradient(colors: [navy, accentDark], begin: Alignment.topLeft, end: Alignment.bottomRight);
}

ThemeData appTheme() {
  final scheme = ColorScheme.fromSeed(seedColor: AppColors.accent).copyWith(
    primary: AppColors.accent,
    surface: Colors.white,
    onSurface: AppColors.text,
    outline: AppColors.muted,
    error: AppColors.danger,
  );
  final rounded = RoundedRectangleBorder(borderRadius: BorderRadius.circular(12));
  OutlineInputBorder input(Color color, [double width = 1]) => OutlineInputBorder(
    borderRadius: BorderRadius.circular(12),
    borderSide: BorderSide(color: color, width: width),
  );

  return ThemeData(
    colorScheme: scheme,
    scaffoldBackgroundColor: AppColors.background,
    appBarTheme: const AppBarTheme(
      backgroundColor: AppColors.navy,
      foregroundColor: Colors.white,
      elevation: 0,
      scrolledUnderElevation: 0,
      titleTextStyle: TextStyle(color: Colors.white, fontSize: 20, fontWeight: FontWeight.w600),
    ),
    inputDecorationTheme: InputDecorationThemeData(
      filled: true,
      fillColor: Colors.white,
      border: input(AppColors.border),
      enabledBorder: input(AppColors.border),
      focusedBorder: input(AppColors.accent, 1.6),
      errorBorder: input(AppColors.danger),
      focusedErrorBorder: input(AppColors.danger, 1.6),
    ),
    filledButtonTheme: FilledButtonThemeData(
      style: FilledButton.styleFrom(
        minimumSize: const Size(64, 46),
        shape: rounded,
        textStyle: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600),
      ),
    ),
    outlinedButtonTheme: OutlinedButtonThemeData(
      style: OutlinedButton.styleFrom(
        minimumSize: const Size(64, 46),
        shape: rounded,
        side: const BorderSide(color: AppColors.border),
        textStyle: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600),
      ),
    ),
    navigationBarTheme: NavigationBarThemeData(
      backgroundColor: Colors.white,
      indicatorColor: AppColors.accentSoft,
      height: 68,
      iconTheme: WidgetStateProperty.resolveWith(
        (states) => IconThemeData(color: states.contains(WidgetState.selected) ? AppColors.accentDark : AppColors.muted),
      ),
      labelTextStyle: WidgetStateProperty.resolveWith(
        (states) => TextStyle(
          fontSize: 12,
          fontWeight: states.contains(WidgetState.selected) ? FontWeight.w600 : FontWeight.w500,
          color: states.contains(WidgetState.selected) ? AppColors.accentDark : AppColors.muted,
        ),
      ),
    ),
    snackBarTheme: SnackBarThemeData(behavior: SnackBarBehavior.floating, shape: rounded),
    floatingActionButtonTheme: const FloatingActionButtonThemeData(backgroundColor: AppColors.accent, foregroundColor: Colors.white),
  );
}
