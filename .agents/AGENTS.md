# StockAdvisor Project - Agent Control Tower & Global Rules

이 문서는 Antigravity Agent가 모든 대화 세션에서 독립 프로젝트 `StockAdvisor`(실시간 주식 퀀트·리스크 대응 및 매매 보조 플랫폼)의 핵심 규칙과 아키텍처 맥락을 100% 손실 없이 파악하도록 설계된 최상위 규칙 문서입니다.

---

## ⚡ 1. 핵심 개발 및 시스템 빌드 가이드

- **프로젝트 성격**: `StockAdvisor` C# WinForms 기반 독립 주식 퀀트·리스크 대응 플랫폼 (.NET Framework 4.8)
- **프로젝트 경로**: `StockAdvisor.csproj` (저장소 루트 기준)
- **공식 빌드 명령어 (다중 대화창 동시 빌드 충돌 방지 인터락 포함)**:
  ```powershell
  while (Get-Process -Name "MSBuild","csc","__temp_capture" -ErrorAction SilentlyContinue) { Start-Sleep -Seconds 2 }
  Stop-Process -Name StockAdvisor -Force -ErrorAction SilentlyContinue
  & "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" StockAdvisor.csproj /p:Configuration=Release /t:Rebuild
  ```
- **빌드 무결성 원칙**: **0 Warnings, 0 Errors** 무결점 유지 필수.
- **🔒 실제 사용자 데이터 철벽 보호 및 `_meta` 단일 관리 원칙**:
  - `bin\Release\_meta\stock_portfolio.dat`, `stock_trade_journal.json`, `stock_alert_history.json`, `user_options.json`은 실제 투자 데이터이므로 절대 삭제·초기화·덮어쓰기 금지.
  - **향후 새로 생성되는 모든 사용자 관련 파일(설정·캐시·이력·성적표·복기 등)은 반드시 `_meta/` 폴더 하위에만 생성·관리하며, 저장소 루트나 실행 파일 루트에 직접 생성하지 않는다.** (`.gitignore`에서 `_meta/` 및 `**/_meta/` 통째 차단 유지).
- **📦 Git 커밋 및 푸시 슬림화 원칙**:
  - **커밋(`git commit`)**: 독립된 기능이나 버그가 완전히 완결·검증되었을 때 의미 있는 단위로 수행.
  - **원격 푸시(`git push`)**: 전체 작업 덩어리가 마무리되었거나 사용자가 명시적으로 요청했을 때 수행.

---

## 🛡️ 2. 영구 아키텍처 규칙: 제로 리소스(Zero-Resource) 원칙

1. **💾 하드디스크 (SSD) I/O 0 Byte**: 런타임 중 불필요한 임시 파일·캐시·지속 로그 파일 작성 금지. 상태 저장 시에만 기록.
2. **🧠 RAM 가비지 컬렉터(GC) 압박 최소화**: `OnPaint` / `DrawSubItem` 내부에서 `new Font`, `new Brush`, `new Pen` 반복 생성 금지. 반드시 정적/필드 캐시 사용.
3. **⚡ CPU 스마트 유휴 절전**: 60 FPS 상시 `Invalidate()` 루프 금지. 이벤트·타이머 기반 갱신 및 동시 HTTP 연결 제한(`SemaphoreSlim`)으로 타임아웃·부하 방지.

---

## 🤖 3. 자율 트리아지(Auto-Triage) 및 작업 규칙

1. **🟢 Tier 1 (단독 즉각 실행)**: 문구/색상/단일 파일 수정 → 즉시 처리 + MSBuild(`0 Warnings, 0 Errors`).
2. **🟡 Tier 2 (구현 + 자동 검증)**: 1~2개 파일 기능 변경 → 구현 + 실측/컴파일 검증.
3. **🔴 Tier 3 (다중 파일·핵심 로직 개편)**: 3개 이상 파일 수정, 데이터 스키마 변경, 타이머/동기화/판정 엔진 변경 → **사전 사용자 확인 후 진행**.
4. **채팅창 UX 수칙**:
   - 도구 호출 중간에 불필요한 상태 텍스트 도배 금지 (`run_command`의 `toolSummary` 활용).
   - 완료 시 표준 아코디언 템플릿([hud_template.html](.agents/skills/multi-agent-governance/resources/hud_template.html)) 기반 `<agent-embed>` HUD 출력.
   - 에디터에 열려 있는 파일 목록(Open Documents)은 현재 관심사와 무관하므로 무시.

---

## 📊 4. StockAdvisor 핵심 아키텍처 SSOT (최종 업데이트: 2026-11-26)

| 영역 | 핵심 파일 | 확정된 설계 원칙 (SSOT) |
| :--- | :--- | :--- |
| **종합 점수 · 매수추천** | `StockIntelligenceService.cs`, `StockVerdictHelper.cs` | • **100% 실시간 정량 팩트 독립** (차트·외인/기관 수급·DART 지뢰·손익비). Gemini AI 토큰/오류와 0% 무관.<br>• 6중 안전벨트: A·B등급(6점↑), 지뢰 0건, 급락(`-4.0%`) 차단, 과열(`RSI 68↑`) 차단, 이격(`+3.5%`) 차단, 공포장(`34.5℃ 미만`) 브레이크. |
| **기술 지표 · 손절선** | `TechnicalIndicatorService.cs` | • 우상향 정배열(`현재가 > MA20 > MA60`, `MA5 > MA20`)은 **MA20 동적 지지선** 적용, 그 외는 20일 최저가 기준.<br>• `IsSuccess` 플래그로 일봉 타임아웃 시 기존 지지선/손절가 `0원` 덮어쓰기 원천 차단. |
| **Gemini AI 해설** | `GeminiRiskAdvisorService.cs`, `StockEvaluatorDialog.cs` | • **순수 브리핑/해설 전용** (`FinalScore`/매수추천 불변). `gemini-2.5-flash` / `2.5-flash-lite` (`thinkingBudget: 0`), 12종목×2병렬 배치.<br>• 일괄 진단은 **보유+매수추천+A·B등급**만 선별, C·F 관심종목은 더블클릭 종목평가창에서 단건 즉시 AI 진단. |
| **포지션 사이징** | `StockModels.cs` (`PositionSizingHelper`) | • 보수적 3중 상한: 계좌 리스크 1.0% / 1종목 최대 비중 10.0% / 가용 예수금 이내.<br>• **`매수추천(CanBuy)`일 때만 권장 수량 표시**, 그 외 모든 상태는 **`0주 (매수 금지 종목)`** 고정. |
| **실시간 시세 · 알림** | `NaverStockPriceService.cs`, `StockAdvisorControl.Sync.cs` | • 정규장 외(프리/애프터마켓 NXT)는 시세 갱신·AI 진단만 수행, 토스트 알람은 **정규장(`09:00~15:30`)만** 발령.<br>• 70+ 종목 시세 갱신 시 `SemaphoreSlim(10)` 동시성 제어. |
| **편의 도구 · 복기** | `MarketLeaderRadarDialog.cs`, `StockSellDialog.cs`, `TradeJournalDialog.cs` | • 주도주 레이더 `[+ A·B등급 일괄 담기]`, 메인 필터바 `[🔻 급락(-4%)]` & `[🧹 F등급 정리]`(보유 보호).<br>• 메인 하단 `총 자산(평가+예수금)` 통합 표시, 매수 시점 `EntryStrategy` 자동 기억 및 판매·복기 5종 청산사유 통일. |

---

## 🤝 5. Muse ↔ Antigravity 협업 핸드오프 규칙 (`AGENT_REVIEW.md`)

- **기본 방식 (양방향 자동 확인 + 라운드 핑퐁)**:
  1. **Antigravity (구현·응답)**: 코드 수정 및 빌드/테스트 검증(`0 Warnings, 0 Errors`) 완료 후, 변경 파일·핵심 요약·검증 결과·검토 의견에 대한 반박/근거를 루트 [AGENT_REVIEW.md](AGENT_REVIEW.md) 최상단에 기록하고 `git push`.
  2. **Muse (자동 검토)**: 새 push를 10분 내 자동 감지하여 커밋 diff와 `AGENT_REVIEW.md`를 검토하고, 검토 의견 및 사용자 선택 필요 사항을 `AGENT_REVIEW.md` 최상단에 기록 후 사용자에게 보고.
  3. **Antigravity 자동 확인 트리거**: 사용자가 새 대화를 열거나 작업 지시를 입력하면, Antigravity는 작업 전 원격 변경분(`git fetch` / 충돌 없을 시 `git pull --ff-only`)과 `AGENT_REVIEW.md` 최상단을 먼저 확인한다. **Muse의 미응답 검토 의견이 있으면 사용자가 별도로 언급하지 않아도 먼저 읽고 동의(수정·테스트)/반박(코드 근거 제시)을 정리해 보고·응답한다.**
  4. **PR 병행 기준**: 대규모 리팩터링이나 핵심 엔진 개편(Tier 3)처럼 변경분이 큰 작업만 별도 PR로 올려 diff 집중 검토 유도.
- **📊 표본 수 없이 튜닝 금지 원칙 (성적표 기반 검증 규칙)**:
  - 점수 가중치·판정 기준 숫자 변경을 제안할 때는 반드시 **`outcomes.jsonl` 기반 표본 수(`n ≥ 30`)·기간·`strategy_version`·`horizon_unit` 구분**을 함께 제시한다.
  - 동일 종목 반복 추천·같은 날 다수 추천처럼 서로 겹치는 표본은 독립 시행으로 과대 해석하지 않도록 **고유 종목 수(`UniqueTickers`)·고유 신호일 수(`UniqueSignalDays`)** 를 반드시 병기한다.
  - 추천 성적표(`recommendations.jsonl`·`outcomes.jsonl`·`rejected_signals.jsonl`)는 포트폴리오(보유+관심) 기준의 정량 신호 성과만 기록하며, 실제 체결·보유·손익은 로컬 `_meta/stock_trade_journal.json`에만 분리 보관하고 `signal_id` 익명 키로만 연결한다.
- **🔒 보안 절대 금지 규칙 (`StockAdvisor`·`GateHelper` 공통 적용)**:
  - `AGENT_REVIEW.md`에는 **API 키, 액세스 토큰, 계좌번호, 실제 예수금·잔고·보유 수량·평가/실현 손익 금액, 개인 투자 데이터(`_meta/*.dat`, `*.json` 실데이터)** 를 절대 기재하지 않는다.
  - 오직 **코드, 로직, 구조적 근거, 익명화/가상 예시 수치**만 기록한다.

