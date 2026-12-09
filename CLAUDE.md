# TrayMemo — 작업표시줄 트레이 상주 메모 앱

Windows 스티커 메모와 비슷하지만, 바탕화면에 붙어 있지 않고 **시스템 트레이(작업표시줄 알림 영역)에 숨어 있다가 필요할 때만 꺼내 쓰는** 가벼운 메모 앱.

## 핵심 사용 흐름 (이 동작이 제품의 전부다 — 절대 깨지면 안 됨)

1. 앱 실행 → 창 없이 트레이 아이콘만 표시.
2. 트레이 아이콘 **좌클릭** 또는 **전역 단축키(기본 `Ctrl+Alt+M`)** → 메모 창이 작업표시줄 근처에 나타나고 입력란에 바로 포커스(Windows가 활성화를 거부하는 드문 경우는 클릭 후 입력 — 아래 “포커스와 입력” 참고).
3. 다음 중 하나로 다시 숨김: 창 밖 클릭(포커스 잃음), `Esc`, 트레이 아이콘 다시 클릭, 단축키 다시 누름, 창의 `X` 버튼.
4. **`X` 버튼은 종료가 아니라 숨김**이다. 실제 종료는 트레이 아이콘 **우클릭 메뉴 → 종료**로만.
5. 내용은 자동 저장(입력 시 메모리에 반영 → 500ms 디바운스로 디스크 기록, 숨김·종료 시 즉시 flush). 저장 버튼은 없다. 다시 열면 마지막 상태 그대로.

## 기술 스택

- **C# / .NET 10 (LTS) / WPF**, `net10.0-windows`, `OutputType=WinExe`
  - .NET 8은 2026-11-10에 지원 종료되었으므로 .NET 10을 사용한다.
- 트레이 아이콘: `System.Windows.Forms.NotifyIcon` (`UseWPF` + `UseWindowsForms`). 외부 트레이 라이브러리는 쓰지 않는다.
- 전역 단축키: Win32 `RegisterHotKey` (P/Invoke, `HwndSource` 훅으로 `WM_HOTKEY` 수신)
- 저장: `System.Text.Json`
- 외부 NuGet 패키지는 **꼭 필요할 때만**, 추가 전 사용자에게 확인. (테스트 프로젝트의 xUnit은 예외)

## 개발 환경

```powershell
dotnet --list-sdks                       # 10.x가 없으면 ↓
winget install Microsoft.DotNet.SDK.10
```

## 명령어

```powershell
dotnet build                                   # 빌드 (TreatWarningsAsErrors)
dotnet run --project src/TrayMemo              # 실행 (트레이 아이콘 확인)
dotnet run --project src/TrayMemo -- --trace   # 이벤트 추적 로그: %APPDATA%\TrayMemo\trace.log
dotnet test                                    # 테스트
dotnet publish src/TrayMemo -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

- 게시물은 **프레임워크 종속 x64 단일 exe**다. 실행 PC에 x64 **.NET 10 Desktop Runtime**이 필요하다.
- 실행 중인 인스턴스가 exe를 잠가 빌드가 실패하면 **트레이 메뉴 → 종료**로 끈다. `Stop-Process`는 마지막 저장을 건너뛰므로 최후 수단으로만.
  - 사용자가 테스트 중일 수 있으므로 Claude/Codex는 실행 중인 TrayMemo를 임의로 끄지 않는다. 대신 `-c Release`로 빌드·테스트해 검증한다.

## 프로젝트 구조 (목표)

```
TrayMemo.slnx
src/TrayMemo/
  App.xaml(.cs)            # 진입점. 단일 인스턴스, 서비스 초기화, 종료/정리 순서
  TrayIconService.cs       # NotifyIcon, 좌클릭=토글, 우클릭 메뉴. WinForms 타입은 여기서만
  HotkeyService.cs         # RegisterHotKey/UnregisterHotKey
  WindowController.cs      # 창 표시 상태의 단일 관리자(토글/표시/숨김/배치는 전부 여기로)
  MemoWindow.xaml(.cs)     # 메모 창 UI
  WindowPlacement.cs       # 위치 계산 순수 함수 (테스트 대상)
  MemoStore.cs             # 로드/저장 직렬화, 원자적 쓰기, 손상 복구 + Log(추적 로그)
  StartupRegistration.cs   # Windows 시작 시 실행(HKCU Run + StartupApproved). 아래 "시작 시 실행" 참고
  Native/NativeMethods.cs  # 모든 P/Invoke 선언은 여기에만
  Assets/tray.ico          # 16~256px PNG 묶음
  app.manifest             # PerMonitorV2 DPI 인식
tests/TrayMemo.Tests/      # MemoStore, WindowPlacement, StartupRegistration 단위 테스트
```
`StartupRegistration.cs`(시작 시 실행)는 2단계에서 구현 완료됨. 남은 2단계 항목인 `Settings.cs`(단축키·창 크기)는 아직 추가하지 않았다.

- csproj의 `NoWarn WFO0003`: WinForms 진입점용 분석기 규칙이다. 이 앱은 WPF 진입점이므로 DPI는 매니페스트로 설정하는 것이 맞다. 제거하지 말 것.

## 구현 규칙 (반드시 지킬 것)

### 창 표시 상태
- `MemoWindow`: `ShowInTaskbar=False`, `WindowStyle=None`, `ResizeMode=CanResizeWithGrip`, `Topmost=True`. 작업표시줄에 버튼이 생기면 안 된다.
- 창은 **한 번만 생성**하고 `Show()`/`Hide()`로 재사용한다.
- `Closing`에서 `e.Cancel = true` 후 숨김 — 단, 앱 종료 중(`_isExiting`)이면 통과.
- 표시 상태는 **`WindowController` 한 곳이 UI Dispatcher에서만** 바꾼다. 트레이·단축키·두 번째 인스턴스 요청 모두 여기로 보낸다.
- **트레이 클릭 vs `Deactivated` 충돌:** 트레이를 누르면 창이 먼저 포커스를 잃어 숨겨지고, 이어진 클릭이 다시 열어버린다. 해결 원칙: 트레이 좌클릭은 **그 클릭으로 인한 비활성화 직전의 표시 상태**를 기준으로 한 번만 토글한다.
  - `NotifyIcon.MouseDown`과 WPF `Deactivated`의 **상대 순서를 전제하지 않는다**(Shell 콜백이라 보장 없음).
  - 현재 구현(`WindowController`): 
    - MouseDown이 먼저 오면 → MouseDown 시점의 `IsVisible`로 숨김 의도를 결정.
    - Deactivated가 먼저 오면 → 그 순간 **왼쪽 버튼이 눌린 채 + 포그라운드나 커서 아래 창이 작업표시줄 클래스**일 때만 시각을 기록하고, 400ms 안에 온 트레이 MouseDown을 같은 클릭으로 본다.
    - 일반 앱 클릭으로 숨긴 경우에는 시각을 기록하지 않으므로 “다른 앱 클릭 직후 트레이로 다시 열기”는 막히지 않는다. 남은 한계: 작업표시줄 빈 곳 클릭 후 400ms 안의 트레이 클릭은 무시된다.
  - **미완료:** 일반 트레이 영역과 숨겨진 아이콘 영역(^)에서 실제 순서를 `--trace`로 계측해 아래 표에 기록하고, 결과에 따라 방식을 확정한다. 각 행에 Windows 버전, 아이콘 위치(일반/숨김 ^), 관찰된 `MouseDown`↔`Deactivated` 순서와 간격(ms)을 적는다.
    | Windows 버전 | 아이콘 위치 | 관찰된 순서 | 간격(ms) | 비고 |
    |---|---|---|---|---|
    | _(아직 없음)_ | | | | |

### 포커스와 입력
- 표시 후 `Activate()`를 요청하고, **실제로 활성화된 뒤** 입력란에 `Focus()`. 필요하면 `SetForegroundWindow`를 쓰되 Windows가 거부할 수 있음을 전제한다.
  - 활성화 성공 → 즉시 타이핑 가능해야 한다(정상 경로, 트레이 클릭·단축키에서는 거의 항상 이쪽).
  - 활성화 거부 → 창을 표시한 채 유지하고, 입력란 클릭 후 입력 가능하면 된다. 이 경우 곧바로 `Deactivated`로 숨겨지면 안 된다(활성화된 적 없는 창은 숨김 대상 아님).
- **한글 IME:** `Esc`는 입력기가 소비하지 않은 경우에만 창을 숨긴다(조합 취소가 창 숨김으로 바뀌면 안 됨). 조합 중 외부 클릭으로 숨길 때 조합 중이던 글자가 유실되지 않아야 한다.

### 창 위치 (멀티모니터/DPI)
- `SystemParameters.WorkArea`는 **주 모니터만** 반환하므로 쓰지 않는다.
- 기준 모니터: 트레이 클릭은 **클릭 시점 커서가 있는 모니터**, 단축키는 **포그라운드 창이 있는 모니터**, 둘 다 없으면 주 모니터.
- `MonitorFromPoint`/`GetMonitorInfo`로 모니터 경계(`rcMonitor`)와 작업 영역(`rcWork`)을 얻는다. `rcWork`는 **창을 안에 넣는 영역**으로만 쓴다.
- 작업표시줄 방향은 `rcMonitor`와 `rcWork`의 차이로 단정하지 않는다(다른 앱바, 자동 숨김, 작업표시줄 없는 보조 모니터). `SHAppBarMessage(ABM_GETTASKBARPOS)`로 얻은 작업표시줄이 대상 모니터에 있으면 그쪽 모서리에, 확인할 수 없으면 `rcWork`의 **우하단**에 배치한다.
- 계산은 **물리 픽셀** 기준으로 하고, 창 크기(DIP)를 대상 모니터 DPI로 환산한다. 가상 화면 좌표는 **음수일 수 있다**. 작업 영역 안으로 클램프한다.
- 이 계산은 `WindowPlacement`의 순수 함수로 두고 단위 테스트한다(여러 모니터 배치·DPI·작업표시줄 방향 케이스).

### 전역 단축키
- 앱 시작 시 UI 스레드에서 `new WindowInteropHelper(window).EnsureHandle()`로 **창을 띄우지 않고 HWND를 먼저 만든다** — 그래야 첫 표시 전에도 단축키가 동작한다.
- 훅 설치 → `MOD_NOREPEAT` 포함해 등록(누르고 있어도 한 번만 토글) → 자기 ID의 `WM_HOTKEY`만 처리.
- 등록 실패(다른 앱 선점) 시 크래시하지 말고 Win32 오류를 기록, 트레이 풍선 알림으로 알린 뒤 트레이만으로 계속 동작.
- 종료 순서: 단축키 해제 → 훅 제거 → 창/HWND 정리.

### WPF + WinForms 혼용
- `UseWindowsForms` + `ImplicitUsings`는 `System.Windows.Forms`, `System.Drawing`을 **전역 using**으로 넣어 `Application`, `MessageBox`, `Point`, `ContextMenu`, `MenuItem` 등이 충돌한다. csproj에서 제거한다:
  ```xml
  <ItemGroup>
    <Using Remove="System.Windows.Forms" />
    <Using Remove="System.Drawing" />
  </ItemGroup>
  ```
- WinForms 타입은 `TrayIconService.cs`에서만, 완전한 이름 또는 별칭(`using WinForms = System.Windows.Forms;`)으로 사용.

### 트레이 아이콘 수명
- `NotifyIcon`, 메뉴, 아이콘 리소스는 **WPF UI 스레드에서** 생성·정리한다.
- 정상 종료 경로에서 반드시 `NotifyIcon.Dispose()` (안 하면 유령 아이콘).
- Explorer가 재시작되어도 아이콘이 **하나만** 복구되고 클릭·메뉴가 동작해야 한다(`TaskbarCreated`는 NotifyIcon이 처리하지만 반드시 확인).

### 앱 수명 / 단일 인스턴스
- `ShutdownMode="OnExplicitShutdown"`. 종료는 트레이 메뉴 → 종료에서만.
- **트레이 메뉴 → 종료:** 최신 메모가 디스크에 반영된 것을 **확인한 뒤** `Application.Current.Shutdown()`. 저장이 실패하면 종료하지 말고 “다시 시도 / 저장하지 않고 종료” 선택을 보여준다.
- `Application.SessionEnding`(로그오프/재부팅): 짧은 제한 시간 안에 최종 저장을 동기적으로 시도한다(취소는 하지 않음). **주의: `FlushNow(timeout)`의 제한 시간은 `_writeLock` 획득 대기에만 적용된다** — 잠금을 얻은 뒤의 실제 디스크 I/O와 `Dispose()`의 잠금 대기에는 상한이 없다. 전체 종료 시간 상한이 필요해지면 구현을 보완해야 한다.
- 단일 인스턴스: 이름 있는 `Mutex`(`Local\TrayMemo_SingleInstance`)로 **저장소를 열기 전에** 판정한다.
- 두 번째 실행은 기존 인스턴스에 “표시” 요청(이름 있는 `EventWaitHandle`)을 보내고 종료한다. 기존 인스턴스가 아직 수신 준비 전일 수 있으므로 짧은 제한 시간 동안 재시도한다. 수신 측은 요청을 UI Dispatcher로 넘긴다.
  - AutoReset 이벤트는 신호 상태를 유지하므로 리스너가 뜨기 전에 온 요청도 처리된다(2026-12-07 동시 실행 경쟁에서 실측 확인).
  - 알려진 한계(의도적으로 미처리): 첫 인스턴스가 **종료 중일 때** 두 번째 실행이 오면 요청이 유실될 수 있다. 다시 실행하면 해결되므로 수신 확인(ack)은 넣지 않는다.
- 정리 순서(`App.Cleanup`): 저장(제한 시간) → 단축키 해제 → 트레이 아이콘 Dispose → 창 Close → 저장소 Dispose(잠금 해제) → 리스너 스레드 종료 확인 → 대기 핸들 폐기 → Mutex 해제. `SessionEnding`에서도 HWND가 살아 있을 때 같은 정리를 한다.
- 같은 사용자가 여러 Windows 세션에서 실행하면 Mutex는 각자 잡힌다 → `MemoStore`가 데이터 폴더의 잠금 파일(`FileShare.None`)을 잡는다. 이미 잠겨 있으면 “다른 세션에서 사용 중”을 알리고 **쓰기 차단 모드**(아래 저장 규칙)로 동작한다.

### 저장 (사용자 데이터 — 가장 보수적으로)
- 경로: `%APPDATA%\TrayMemo\` (`Environment.SpecialFolder.ApplicationData`). 현재 저장 파일은 `memo.json`(내용, JSON에 `version` 필드)과 잠금 파일 `memo.lock`뿐이다. 시작 시 실행 설정은 HKCU 레지스트리에 둔다. `settings.json`은 `Settings.cs`(2단계 미구현)와 함께 추가될 예정이며 **아직 없다**.
- **저장은 한 경로로 직렬화한다.** 입력은 `Submit`이 메모리 스냅샷(`_latestText`/`_latestSeq`)만 갱신하고, 디바운스(500ms)·창 숨김·종료·세션 종료 모두 공통 `FlushNow()`를 호출한다. `FlushNow`는 `_writeLock`을 잡은 뒤 그 시점의 최신 스냅샷을 기록하므로 동시에 두 쓰기가 일어나지 않고, 오래된 스냅샷이 나중에 덮어쓰지 않는다(`_savedSeq` 비교).
- **원자적 쓰기:** 같은 폴더의 `memo.json.tmp`에 쓰고 `Flush(flushToDisk: true)` 후 닫는다 → 기존 파일이 있으면 `File.Replace`, 최초 저장이면 `File.Move`.
- 저장 실패 시 “미저장” 상태를 유지하고(다음 저장에서 재시도) 사용자에게 알린다. 조용히 삼키지 않는다.
- **로드 실패는 원인별로 다르게 처리:**
  | 상황 | 동작 |
  |---|---|
  | 파일 없음 | 빈 메모로 시작, 자동 저장 허용 |
  | JSON 손상 | 원본을 `memo.corrupt-<timestamp>.json`으로 보관 → **보관 성공 시에만** 빈 메모 + 자동 저장 허용 |
  | 보관 실패 / 읽기 오류(권한·잠금) / 미지원 `version` | 기존 파일 보존, **자동 저장 중지**, 원인 알림 |
- **쓰기 잠금 → 로드/복구 → 저장** 순서. 잠금은 로드·손상 파일 보관(이동)보다 **먼저** 획득하고 앱의 마지막 쓰기가 끝날 때까지 유지한다.
- **쓰기 차단 모드:** 잠금 획득 실패, 읽기 오류, 미지원 `version`, 손상 원본 보관 실패 중 하나면 진입한다. 이 모드에서는 디바운스·숨김·종료·세션 종료 저장과 손상 파일 이동까지 **모든 쓰기를 막는다**(`Submit`·`FlushNow` 모두 `IsWriteBlocked`면 즉시 반환). 더해 **입력란 자체를 읽기 전용(`Editor.IsReadOnly`)으로 열고** 상태줄에 “읽기 전용”과 원인(`BlockReason`)을 표시한다 — 메모를 덮어쓰지 않도록 편집 자체를 차단한다.
- 원칙: **어떤 경우에도 사용자 메모를 조용히 덮어쓰지 않는다.**

### 시작 시 실행 (`StartupRegistration`)
- 트레이 우클릭 메뉴 “Windows 시작 시 실행” 체크 항목. 기본값은 꺼짐(사용자가 켠다).
- 등록: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`의 `TrayMemo` = `"<exe 경로>"`(따옴표 필수). 관리자 권한 불필요.
- 명령줄(따옴표 포함)이 260자를 넘으면 등록을 거부하고 이유를 알린다(Run 키 제한).
- 켜짐 판정 = Run 값에서 exe 경로를 꺼낼 수 있음(빈 값은 미등록) **그리고** `...\Explorer\StartupApproved\Run`의 `TrayMemo` 첫 바이트가 홀수(비활성)가 아님. Windows 설정 → 시작 앱에서 끈 상태를 반영하기 위함. 메뉴를 열 때마다 다시 읽는다.
- 앱 메뉴에서 켜면 StartupApproved의 비활성 표시를 지운다(사용자의 최신 명시적 선택). 끌 때는 Run 값만 지운다.
- `RepairIfMoved`: 등록된 exe가 **존재하지 않을 때만** 현재 경로로 갱신. 등록된 exe가 있으면 절대 덮어쓰지 않는다(개발 빌드 실행이 배포본 등록을 빼앗지 않게).
- `dotnet TrayMemo.dll`로 실행되면 `ProcessPath`가 dotnet.exe이므로 메뉴를 비활성화한다.
- 테스트는 실제 Run 키를 절대 건드리지 않고 `HKCU\Software\TrayMemoTests\<Guid>` 임시 키를 쓴다.
- 개발 빌드(`bin\Debug`)로 켜두면 빌드 폴더를 지우거나 옮길 때 등록이 깨진다 → 실사용은 `publish`한 exe를 고정 위치에 두고 그 exe에서 켠다.

### 코드 스타일
- `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`(위 Using Remove 포함), 경고를 무시하지 않는다.
- MVVM 프레임워크 없이 code-behind + 서비스 클래스. 규모가 커지면 그때 분리.
- UI 문자열은 한국어. 주석은 “왜”가 필요한 곳(Win32 꼼수, 이벤트 순서 등)에만.

## 범위

### MVP (1단계) — 여기까지 먼저 완성
- 트레이 상주, 좌클릭 토글, 우클릭 메뉴(열기 / 종료)
- 단일 메모(여러 줄 텍스트), 자동 저장/복원
- 포커스 잃으면·Esc·X로 숨김
- 전역 단축키 `Ctrl+Alt+M`
- 단일 인스턴스

### 2단계 (MVP 완료 후, 요청 시)
- ✅ Windows 시작 시 자동 실행 토글 — 아래 “시작 시 실행” 참고
- 창 크기 기억, 글꼴 크기 조절(`Ctrl+휠`)
- 고정(핀) 모드: 켜면 포커스를 잃어도 숨기지 않음
- 다크/라이트 테마(시스템 설정 따름)

### 하지 않는 것 (명시적 요청 없이는 추가 금지)
- 여러 장의 메모 / 탭, 서식 있는 텍스트(RTF), 이미지 첨부
- 클라우드 동기화, 계정, 네트워크 통신
- 바탕화면에 떠 있는 스티커 형태
- 설치 프로그램(MSI 등) — 배포는 단일 exe

## 저장소 / Git

- 원격: https://github.com/wanidev21/hide_memo (기본 브랜치 `main`)
- `main`에 직접 커밋하지 않는다(최초 커밋 제외). 작업 단위로 브랜치를 만든다: `feat/…`, `fix/…`, `docs/…`, `test/…`
- 커밋/푸시/PR은 사용자가 요청할 때만. `gh` CLI는 설치되어 있지 않다 — PR이 필요하면 설치 여부를 먼저 묻는다.
- 병합: 1인 프로젝트이므로 PR 없이 기능 브랜치를 `main`에 **fast-forward 병합**(`git merge --ff-only`) 후 둘 다 푸시한다. ff가 안 되면 rebase 후 다시 시도하고, 충돌은 사용자에게 알린다.
- 실사용 배포본: `C:\Tools\TrayMemo\TrayMemo.exe` (시작 프로그램에 등록됨). 갱신하려면 트레이에서 종료 → 같은 경로로 `dotnet publish` → 재실행.
- 커밋 전: `dotnet build`(경고 0) + `dotnet test` 통과. 커밋 메시지는 한국어 한 줄 요약 + 필요 시 본문.
- 커밋 금지: `bin/`, `obj/`, `publish/`, `trace.log`, 사용자 메모 데이터(`%APPDATA%\TrayMemo\*`), `.claude/settings.local.json`.

## Codex 협업 규칙

이 프로젝트는 Claude Code와 Codex(`mcp__codex__codex` 도구)가 함께 작업한다.

- **역할:** Claude가 주도(설계·구현·통합·사용자 소통). Codex는 **교차 리뷰어 + 세컨드 오피니언**.
- **Codex에 맡기는 일**
  - 단계별 구현이 끝날 때마다 변경 파일 리뷰 (특히 Win32/P/Invoke, 이벤트 순서, 저장 로직)
  - 판단이 갈리는 설계 문제의 독립 의견 (Claude의 결론을 먼저 알려주지 말고 질문만 준다 — 편향 방지)
  - 범위가 명확히 닫힌 작업(예: “`WindowPlacement` 단위 테스트 작성”)의 위임 구현
- **샌드박스:** 기본 `read-only`. 파일 수정을 맡길 때만 `workspace-write`, 프롬프트에 **수정 허용 파일 목록**을 명시한다. Claude와 Codex가 같은 파일을 동시에 고치지 않는다.
- **Codex 결과는 그대로 믿지 않는다.** 지적마다 Claude가 타당성을 검증하고 채택/기각을 사용자에게 이유와 함께 보고한다. Codex가 수정한 코드도 Claude가 읽고 `dotnet build`/`dotnet test`로 확인한다.
- 의견이 충돌하고 근거로 결론이 안 나면 사용자에게 선택지로 묻는다.
- Codex 프롬프트에는 항상 “`CLAUDE.md`를 먼저 읽을 것”, 작업 범위, 답변 형식(한국어, 중요도 순)을 포함한다.
- Codex `workspace-write` 샌드박스는 **레지스트리 쓰기가 막혀 있다**(HKCU 키 생성 시 UnauthorizedAccessException). 레지스트리 테스트는 Codex가 작성만 하고 실행·검증은 Claude가 한다.
- Codex 작업이 2분을 넘으면 백그라운드로 넘어간다. 기다리는 동안 겹치지 않는 작업(다른 파일, 사본 폴더에서 실행 테스트)을 진행한다. 앱 실행 중에는 `bin/` exe가 잠기므로 스모크 테스트는 scratchpad 사본에서 한다.
- **Codex는 호출 간 기억이 없다.** 재리뷰를 맡길 때는 이전 지적 요약과 변경 내용(diff 또는 바뀐 섹션)을 프롬프트에 함께 넣는다.

## 작업 완료 기준 (Definition of Done)

1. `dotnet build` 경고 없이 통과, `dotnet test` 통과.
   - 주의: `StartupRegistrationTests`는 생성자에서 `HKCU\Software\TrayMemoTests\<Guid>`에 **실제 임시 키를 만든다**(테스트 끝에 지움). 따라서 같은 클래스의 순수 함수 테스트(`BuildCommand`·`ParseExePath` 등)까지 HKCU 쓰기 권한이 있어야 돈다. **전체 `dotnet test` 통과는 HKCU 쓰기가 되는 환경(=Claude)이 실행·확인**하고, 그 사실을 보고에 남긴다. HKCU가 막힌 Codex `workspace-write`에서는 이 테스트가 실패하므로 Codex는 작성·리뷰만 한다(위 "Codex 협업 규칙" 참고).
2. Codex 리뷰를 받고, 지적 사항의 채택/기각을 정리했다.
3. UI 동작은 자동 테스트가 어려우므로 아래 수동 체크리스트 중 **영향받는 항목을 사용자에게 안내**한다(직접 확인했다고 주장하지 말 것):

- [ ] 실행 시 창 없이 트레이 아이콘만 뜬다 / 작업표시줄에 버튼이 없다
- [ ] 트레이 좌클릭으로 열고, 다시 좌클릭하면 닫힌다(깜빡임·재표시 없음)
- [ ] 다른 앱을 클릭해 숨긴 **직후** 트레이 클릭으로 바로 다시 열린다
- [ ] 트레이 아이콘을 길게 눌렀다 놓아도 한 번만 토글된다
- [ ] 트레이 클릭·단축키로 열면 바로 타이핑 가능하다 (숨겨진 아이콘 영역 ^ 안에 있을 때도)
- [ ] 메모를 입력한 직후 트레이 → 종료 → 재실행해도 마지막 글자까지 남아 있다
- [ ] 창 밖 클릭 / Esc / X → 숨김, 앱은 계속 실행 중
- [ ] 한글 조합 중 Esc → 조합만 취소되고 창은 그대로 / 조합 중 외부 클릭 → 글자 유실 없음
- [ ] 입력 후 숨겼다 다시 열면 내용 유지, 트레이에서 종료 후 재실행해도 유지
- [ ] 앱 시작 직후(창을 한 번도 안 연 상태) `Ctrl+Alt+M`이 동작, 길게 눌러도 한 번만 토글
- [ ] 두 번 실행하면 기존 창이 뜨고 트레이 아이콘은 하나뿐이다
- [ ] 종료 후 트레이에 유령 아이콘이 남지 않는다 / Explorer 재시작 후 아이콘 하나만 복구되고 동작한다
- [ ] 작업표시줄 위치(아래/위/좌/우), 보조 모니터(음수 좌표 포함), DPI 100%/150% 혼합에서 창이 화면 안에 위치한다
