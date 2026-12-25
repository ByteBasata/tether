package tether.companion;

/**
 * Calibrated colour palette mirroring Palette.Dark.xaml and Palette.Light.xaml
 * ("The Projection Booth at Dusk") for Android's compositor: pre-composited
 * obsidian glass in Dark and luminous porcelain glass in Light so cards stay
 * neutral and crisp without ambient colour bleed.
 */
final class TetherPalette {
    final boolean dark;

    // Ground & restrained ambient glows
    final int windowStart;
    final int windowMid;
    final int windowEnd;
    final int glowRoseCenter;
    final int glowRoseMid;
    final int glowMintCenter;
    final int glowMintMid;
    final int glowVioletCenter;

    // Surfaces & sheets
    final int glassStart;
    final int glassMid;
    final int glassEnd;
    final int stageStart;
    final int stageEnd;
    final int soundGlow;
    final int sheetStart;
    final int sheetEnd;
    final int sheetOverImageStart;
    final int sheetOverImageEnd;
    final int trackSurface;
    final int chip;
    final int activePill;
    final int buttonFill;
    final int buttonPressed;
    final int inputBg;
    final int inputFocused;
    final int trackBg;
    final int switchThumb;
    final int frameBg;
    final int stateChipBg;
    final int stateChipOverStageBg;

    // Typography
    final int text;
    final int muted;
    final int faint;
    final int onImageText;
    final int onImageMuted;
    final int onAccent;

    // Signal colours
    final int accent;
    final int accentText;
    final int primaryTop;
    final int primaryMid;
    final int primaryBottom;
    final int primaryPressed;
    final int ok;
    final int warn;
    final int bad;

    private TetherPalette(boolean dark) {
        this.dark = dark;
        this.onImageText = 0xFFF4F1F3;
        this.onImageMuted = 0xFFC8C3CF;
        this.onAccent = 0xFFFFF6F8;
        this.frameBg = 0xFF07090F;
        this.stateChipBg = 0xCC0A0D16;
        this.sheetOverImageStart = 0xEB0E111B;
        this.sheetOverImageEnd = 0xD90A0D15;

        this.primaryTop = 0xFFD2688C;
        this.primaryMid = 0xFFB8486C;
        this.primaryBottom = 0xFF963052;
        this.primaryPressed = 0xFFA2385C;

        if (dark) {
            this.windowStart = 0xFF090B11;
            this.windowMid = 0xFF0B0E16;
            this.windowEnd = 0xFF0C0F18;
            this.glowRoseCenter = 0x36A83C64;
            this.glowRoseMid = 0x11A83C64;
            this.glowMintCenter = 0x222E9E86;
            this.glowMintMid = 0x092E9E86;
            this.glowVioletCenter = 0x166A5FB8;

            this.glassStart = 0xF01C202D;
            this.glassMid = 0xEB151824;
            this.glassEnd = 0xF0181C28;
            this.stageStart = 0xF2151926;
            this.stageEnd = 0xEB10131D;
            this.soundGlow = 0x2AD2688C;
            this.sheetStart = 0xF5212636;
            this.sheetEnd = 0xEE1A1E2C;
            this.trackSurface = 0xFF141824;
            this.chip = 0xFF1D2231;
            this.activePill = 0xFF2D3347;
            this.buttonFill = 0xFF222736;
            this.buttonPressed = 0xFF30374B;
            this.inputBg = 0xFF1A1E2C;
            this.inputFocused = 0xFF252B3E;
            this.trackBg = 0xFF2D3244;
            this.switchThumb = 0xFFF7F4F6;
            this.stateChipOverStageBg = 0xFF1E2332;

            this.text = 0xFFF4F1F3;
            this.muted = 0xFFB9B4C0;
            this.faint = 0xFF8E8996;
            this.accent = 0xFFD2688C;
            this.accentText = 0xFFF3A9BF;
            this.ok = 0xFF5FE0BE;
            this.warn = 0xFFF5C86B;
            this.bad = 0xFFFF8D97;
        } else {
            this.windowStart = 0xFFF7F5F9;
            this.windowMid = 0xFFF3EFF6;
            this.windowEnd = 0xFFEFEBF3;
            this.glowRoseCenter = 0x22B8486C;
            this.glowRoseMid = 0x0BB8486C;
            this.glowMintCenter = 0x162E9E86;
            this.glowMintMid = 0x062E9E86;
            this.glowVioletCenter = 0x126A5FB8;

            this.glassStart = 0xFAFFFFFF;
            this.glassMid = 0xF4FAF8FC;
            this.glassEnd = 0xF8FFFFFF;
            this.stageStart = 0xFAFFFFFF;
            this.stageEnd = 0xF2F5F1F9;
            this.soundGlow = 0x1DB8486C;
            this.sheetStart = 0xFAFFFFFF;
            this.sheetEnd = 0xF2F3EFF8;
            this.trackSurface = 0xFFE8E3EE;
            this.chip = 0xFFECE8F2;
            this.activePill = 0xFFFFFFFF;
            this.buttonFill = 0xFFECE8F2;
            this.buttonPressed = 0xFFDFDAE7;
            this.inputBg = 0xFFEEEAF4;
            this.inputFocused = 0xFFFFFFFF;
            this.trackBg = 0xFFD2CCD9;
            this.switchThumb = 0xFFFFFFFF;
            this.stateChipOverStageBg = 0xFFEDE8F3;

            this.text = 0xFF1C1820;
            this.muted = 0xFF5C5566;
            this.faint = 0xFF8B8494;
            this.accent = 0xFFC0547A;
            this.accentText = 0xFF9C3558;
            this.ok = 0xFF12866B;
            this.warn = 0xFFA06A00;
            this.bad = 0xFFC0392B;
        }
    }

    static final TetherPalette DARK = new TetherPalette(true);
    static final TetherPalette LIGHT = new TetherPalette(false);

    static TetherPalette of(boolean dark) {
        return dark ? DARK : LIGHT;
    }
}
