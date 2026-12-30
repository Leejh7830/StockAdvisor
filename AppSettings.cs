namespace GateHelper
{
    public class AppSettings
    {
        public bool RemoveDuplicates { get; set; }
        public bool AutoLogin { get; set; }
        public bool AutoScreenUnlock { get; set; }
        public bool TestMode { get; set; }
        public bool ServerClickConnect { get; set; }
        public int PopupGraceMs { get; set; }
        public bool FavOneClickConnect { get; set; }
        public bool UseUDP { get; set; }
        public bool SaveOption { get; set; }

        // 옵션: Start Operation 시 설정 파일의 비밀번호를 자동 암호화할지 여부
        public bool EncryptCredentialsOnStart { get; set; }

        // AI 샌드박스 옵션: Gemini API Key
        public string GeminiApiKey { get; set; }

        // AI 샌드박스 옵션: 선호 진단 모델 (gemini-1.5-pro, gemini-1.5-flash, gemini-2.0-flash)
        public string GeminiModel { get; set; }

        // AI 샌드박스 옵션: 프로그램 시작 시 AI 데일리 브리핑 백그라운드 자동 예열 여부
        public bool AutoPreloadAiTrend { get; set; }

        // [Muse CV-5] 구 KB증권 연동 필드 (지원 종료 · 미사용 · 기존 user_options.json 역직렬화 하위 호환용)
        public string KbAppKey { get; set; }
        public string KbAppSecretEncrypted { get; set; }
        public string KbAccountNumber { get; set; }
        public bool KbIsMockTrading { get; set; }

        // 시장뉴스 / 글로벌 매크로 자동 수집 활성화 여부 (KR/US 공통 영구 설정)
        public bool EnableMarketNews { get; set; }

        // 실적발표 캘린더·어닝 레이더 기능 활성화 여부 (KR/US 공통 영구 설정, 기본 OFF)
        public bool EnableEarningsRadar { get; set; }

        // 자금흐름·섹터/테마 대장주 기능 활성화 여부 (KR/US 공통 영구 설정, 기본 OFF)
        public bool EnableMoneyFlowLeader { get; set; }

        // 시장별 알림(토스트 + 텔레그램) 허용 여부 (KR/US 공통 영구 설정, 기본 ON)
        public bool EnableKrAlerts { get; set; }
        public bool EnableUsAlerts { get; set; }

        // UI 테마 프리셋 이름 (기본: GateHelper Retro 감성 다크)
        public string UiTheme { get; set; }

        // [Muse CS] 시장별 매매 위탁수수료율 (편도 %, 기본: KR 0.015%, US 0.25%)
        public decimal KrCommissionRatePct { get; set; }
        public decimal UsCommissionRatePct { get; set; }

        public AppSettings() // 옵션 변수들
        {
            RemoveDuplicates = true;
            AutoLogin = false;
            AutoScreenUnlock = false;
            TestMode = false;
            ServerClickConnect = true;
            PopupGraceMs = 30000; // GraceTime Default Value
            FavOneClickConnect = false;
            UseUDP = false;
            SaveOption = false;
            EncryptCredentialsOnStart = false;
            GeminiApiKey = "";
            GeminiModel = "gemini-3.5-flash-lite";
            AutoPreloadAiTrend = false;
            KbAppKey = "";
            KbAppSecretEncrypted = "";
            KbAccountNumber = "";
            KbIsMockTrading = true;
            EnableMarketNews = true;
            EnableEarningsRadar = false;
            EnableMoneyFlowLeader = false;
            EnableKrAlerts = true;
            EnableUsAlerts = true;
            UiTheme = "Retro";
            KrCommissionRatePct = 0.015m;
            UsCommissionRatePct = 0.25m;
        }
    }
}
