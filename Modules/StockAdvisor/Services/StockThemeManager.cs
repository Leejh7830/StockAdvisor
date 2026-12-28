using System;
using System.Collections.Generic;
using System.Drawing;
using MaterialSkin;
using MaterialSkin.Controls;

namespace GateHelper.StockAdvisor.Services
{
    public enum StockThemePreset
    {
        Retro,
        MidnightDark,
        EmeraldQuant,
        RoyalPurple,
        OceanNavy,
        DarkWine,
        ClassicBlue
    }

    public class StockThemeSpec
    {
        public StockThemePreset Preset { get; set; }
        public string Key { get; set; }
        public string DisplayName { get; set; }
        public ColorScheme MaterialScheme { get; set; }
        public Color HostBackColor { get; set; }
        public Color HeaderBackColor { get; set; }
        public Color HeaderTitleColor { get; set; }
        public Color FooterBackColor { get; set; }
    }

    /// <summary>
    /// StockAdvisor 다중 테마 관리자 (GateHelper Retro 포함 7종, 100% UI 표시 전용 · 판정/점수/리소스 무영향)
    /// </summary>
    public static class StockThemeManager
    {
        public static event Action<StockThemeSpec> ThemeChanged;

        private static StockThemePreset _currentPreset = StockThemePreset.Retro;
        private static MaterialForm _managedForm = null;
        public static StockThemePreset CurrentPreset => _currentPreset;

        private static readonly List<StockThemeSpec> _presets = new List<StockThemeSpec>
        {
            new StockThemeSpec
            {
                Preset = StockThemePreset.Retro,
                Key = "Retro",
                DisplayName = "레트로 터미널 (Retro)",
                MaterialScheme = new ColorScheme(Primary.Grey900, Primary.Grey900, Primary.Amber700, Accent.Amber400, TextShade.WHITE),
                HostBackColor = Color.FromArgb(20, 19, 16),
                HeaderBackColor = Color.FromArgb(26, 24, 19),
                HeaderTitleColor = Color.FromArgb(255, 196, 86),
                FooterBackColor = Color.FromArgb(24, 22, 18)
            },
            new StockThemeSpec
            {
                Preset = StockThemePreset.MidnightDark,
                Key = "MidnightDark",
                DisplayName = "미드나잇 다크 (차콜)",
                MaterialScheme = new ColorScheme(Primary.BlueGrey900, Primary.BlueGrey900, Primary.BlueGrey700, Accent.Cyan400, TextShade.WHITE),
                HostBackColor = Color.FromArgb(18, 20, 26),
                HeaderBackColor = Color.FromArgb(20, 25, 36),
                HeaderTitleColor = Color.FromArgb(0, 230, 255),
                FooterBackColor = Color.FromArgb(20, 24, 32)
            },
            new StockThemeSpec
            {
                Preset = StockThemePreset.EmeraldQuant,
                Key = "EmeraldQuant",
                DisplayName = "에메랄드 퀀트 (그린)",
                MaterialScheme = new ColorScheme(Primary.Teal900, Primary.Teal900, Primary.Teal700, Accent.Teal200, TextShade.WHITE),
                HostBackColor = Color.FromArgb(14, 22, 22),
                HeaderBackColor = Color.FromArgb(16, 30, 30),
                HeaderTitleColor = Color.FromArgb(72, 245, 185),
                FooterBackColor = Color.FromArgb(15, 26, 26)
            },
            new StockThemeSpec
            {
                Preset = StockThemePreset.RoyalPurple,
                Key = "RoyalPurple",
                DisplayName = "로열 퍼플 (바이올렛)",
                MaterialScheme = new ColorScheme(Primary.DeepPurple900, Primary.DeepPurple900, Primary.DeepPurple700, Accent.Purple200, TextShade.WHITE),
                HostBackColor = Color.FromArgb(20, 17, 28),
                HeaderBackColor = Color.FromArgb(27, 22, 40),
                HeaderTitleColor = Color.FromArgb(200, 155, 255),
                FooterBackColor = Color.FromArgb(24, 20, 34)
            },
            new StockThemeSpec
            {
                Preset = StockThemePreset.OceanNavy,
                Key = "OceanNavy",
                DisplayName = "오션 네이비 (딥 블루)",
                MaterialScheme = new ColorScheme(Primary.Indigo900, Primary.Indigo900, Primary.Indigo700, Accent.LightBlue200, TextShade.WHITE),
                HostBackColor = Color.FromArgb(16, 20, 30),
                HeaderBackColor = Color.FromArgb(18, 26, 44),
                HeaderTitleColor = Color.FromArgb(100, 210, 255),
                FooterBackColor = Color.FromArgb(18, 24, 38)
            },
            new StockThemeSpec
            {
                Preset = StockThemePreset.DarkWine,
                Key = "DarkWine",
                DisplayName = "다크 와인 (버건디)",
                MaterialScheme = new ColorScheme(Primary.Red900, Primary.Red900, Primary.Red700, Accent.Red200, TextShade.WHITE),
                HostBackColor = Color.FromArgb(24, 17, 20),
                HeaderBackColor = Color.FromArgb(36, 20, 26),
                HeaderTitleColor = Color.FromArgb(255, 145, 160),
                FooterBackColor = Color.FromArgb(30, 18, 22)
            },
            new StockThemeSpec
            {
                Preset = StockThemePreset.ClassicBlue,
                Key = "ClassicBlue",
                DisplayName = "클래식 블루 (기존 기본)",
                MaterialScheme = new ColorScheme(Primary.Indigo500, Primary.Indigo700, Primary.Indigo100, Accent.Pink200, TextShade.WHITE),
                HostBackColor = Color.FromArgb(18, 20, 26),
                HeaderBackColor = Color.FromArgb(20, 25, 36),
                HeaderTitleColor = Color.FromArgb(0, 230, 255),
                FooterBackColor = Color.FromArgb(20, 24, 32)
            }
        };

        public static IReadOnlyList<StockThemeSpec> AllPresets => _presets;

        public static StockThemePreset ParsePreset(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return StockThemePreset.Retro;
            if (Enum.TryParse(key.Trim(), ignoreCase: true, out StockThemePreset parsed))
            {
                return parsed;
            }
            return StockThemePreset.Retro;
        }

        public static StockThemeSpec GetSpec(StockThemePreset preset)
        {
            foreach (var p in _presets)
            {
                if (p.Preset == preset) return p;
            }
            return _presets[0];
        }

        public static StockThemeSpec GetCurrentSpec() => GetSpec(_currentPreset);

        public static StockThemeSpec AttachForm(MaterialForm form, StockThemePreset preset)
        {
            _currentPreset = preset;
            var spec = GetSpec(preset);
            if (form != null)
            {
                _managedForm = form;
                try
                {
                    var skinManager = MaterialSkinManager.Instance;
                    skinManager.Theme = MaterialSkinManager.Themes.DARK;
                    skinManager.ColorScheme = spec.MaterialScheme;
                    // MaterialSkinManager.UpdateBackgrounds()가 자식 커스텀 버튼/패널의 BackColor를
                    // #323232 회색으로 재귀 덮어쓰는 부작용을 원천 차단하기 위해
                    // 초기 부착 직후 관리 목록에서 제거한다(MaterialForm.OnPaint는 ColorScheme을 직접 참조).
                    skinManager.AddFormToManage(form);
                    skinManager.RemoveFormToManage(form);
                    form.BackColor = spec.HostBackColor;
                    form.Invalidate(false);
                }
                catch { }
            }
            return spec;
        }

        public static void DetachForm(MaterialForm form)
        {
            if (form != null && ReferenceEquals(_managedForm, form))
            {
                _managedForm = null;
            }
        }

        public static StockThemeSpec ApplyTheme(StockThemePreset preset)
        {
            _currentPreset = preset;
            var spec = GetSpec(preset);
            if (_managedForm != null && !_managedForm.IsDisposed)
            {
                try
                {
                    var skinManager = MaterialSkinManager.Instance;
                    // 혹시 재등록되어 있더라도 자식 컨트롤 색상 덮어쓰기를 방지
                    skinManager.RemoveFormToManage(_managedForm);
                    skinManager.ColorScheme = spec.MaterialScheme;
                    _managedForm.BackColor = spec.HostBackColor;
                    _managedForm.Invalidate(false);
                    _managedForm.Update();
                }
                catch { }
            }

            ThemeChanged?.Invoke(spec);
            return spec;
        }
    }
}
