# OrleansGameServer

**C# · .NET 10 · Microsoft Orleans로 구현한 2D 자동 사냥 RPG 및 2인 야추 게임 서버입니다.**

TCP 통신, 로그인과 세션, 캐릭터 성장, 필드·던전 전투, 보상 정산, 매치메이킹을 구현하고 Unity 클라이언트와 연결했습니다. 클라이언트는 입력과 화면 연출을 담당하고, 이동·공격·주사위 결과·승패·재화 변경은 서버에서 결정합니다.

구현 과정에서는 **같은 요청이 다시 오거나, 결과를 받기 전에 연결이 끊겼을 때의 처리**에 집중했습니다. 뽑기는 저장된 획득 결과를 다시 반환하고, 던전은 입장·정산 기록으로 환불 여부를 판단하며, 야추는 게임 버전으로 오래된 명령을 구분합니다.

📝 Orleans 학습 정리: https://blog.naver.com/rkdtlsgj/224298880418

[플레이 영상](#플레이-영상) · [서버 구조](#서버-구조) · [주요 기능](#주요-기능) · [핵심 구현 사례](#핵심-구현-사례)

## 플레이 영상

[![로그인부터 캐릭터·편성·필드 사냥·뽑기·던전·2인 야추까지 이어지는 플레이](docs/media/gameplay-routine.gif)](docs/media/gameplay-routine.mp4)

## 서버 구조

```mermaid
flowchart TB
    Unity["Unity 클라이언트"] -->|"TCP / 바이너리 헤더 + JSON"| Transport

    subgraph Host[".NET 호스트 — TCP 서버와 Orleans Silo"]
        Transport["TCP 수신·패킷 해석"] --> Dispatcher["RequestDispatcher"]
        Dispatcher --> Auth["계정 인증·세션 확인"]
        Dispatcher -->|"인증된 계정 ID"| Player["PlayerGrain"]
        Player --> Services["캐릭터·재화·전투·던전 서비스"]
        Player --> Match["YachtMatchmakingGrain"]
        Match -->|"2인 매칭·방 배정"| Room["YachtRoomGrain"]
        Player -->|"굴림·점수 선택"| Room
    end

    Auth --> Accounts[("PostgreSQL / 계정")]
    Auth --> Redis[("Redis / 세션 토큰 매핑")]
    Services --> GameData[("PostgreSQL / 재화·캐릭터·진행도·처리 기록")]
```

TCP 서버와 Orleans Silo는 한 프로세스에서 실행합니다. `PlayerGrain`은 계정별 호출을, `YachtMatchmakingGrain`은 매칭 대기열을, `YachtRoomGrain`은 게임방 상태를 처리합니다. 계정과 게임 데이터는 같은 PostgreSQL 데이터베이스에 저장합니다.

게임 요청의 계정 ID는 인증된 연결에서 가져옵니다. `PlayerGrain`의 키도 이 ID로 선택하므로, 요청 본문에 다른 계정 ID를 넣어 접근하는 방식은 사용하지 않습니다.

| 구성 | 사용 기술 | 역할 |
|---|---|---|
| 서버 실행 | C#, .NET 10, Microsoft Orleans | 계정·대기열·게임방 단위로 요청과 상태 관리 |
| TCP 통신 | `TcpListener`, `System.IO.Pipelines`, `Channel<Packet>` | 분할 수신 처리, 패킷 해석, 연결별 송신 큐 |
| 메시지 | 바이너리 헤더, `System.Text.Json` | 요청·응답 직렬화, 요청 역직렬화에 소스 생성 적용 |
| 인증·세션 | `PasswordHasher`, Redis | 비밀번호 검증, 토큰 교체·만료, 중복 접속 처리 |
| 게임 데이터 | PostgreSQL, EF Core, Npgsql | 재화·캐릭터·진행도 저장, 트랜잭션과 DB 제약 |
| 공유 계약 | `Common`, `net10.0` / `netstandard2.1` | 서버와 Unity가 사용하는 요청·응답·공통 규칙 |
| 화면·조작 | Unity uGUI, 2D 필드, 3D 주사위 | 로그인·모험단·캐릭터·편성·뽑기·던전·야추 화면을 같은 테마로 구성하고 서버와 연결 |

Grain의 순차 처리와 DB 트랜잭션은 역할을 나눴습니다. Grain은 실행 중인 게임 상태를 관리하고, 서비스는 호출마다 `DbContext`를 생성해 재화와 영구 기록을 저장합니다. 재화 잔액은 PostgreSQL을 기준으로 읽으며 Grain이나 Redis에 캐시하지 않습니다.

## 주요 기능

| 기능 | 구현 내용 |
|---|---|
| 계정·세션 | 회원가입, 비밀번호 해시 검증, 7일 세션, 로그인·재접속 시 토큰 교체와 이전 연결 종료 |
| 캐릭터 수집 | 기본 캐릭터 3종, 엘리프 10개로 1회 뽑기, 뽑기 포인트 100점으로 선택 교환 |
| 성장·편성 | 중복 캐릭터는 조각으로 지급, 조각·골드로 최대 5등급 성장, 메인 1명과 서브 최대 2명 편성 |
| 필드 사냥 | 1-1\~1-10 진행, 일반 몬스터 10\~20마리와 보스, 수동·자동 이동과 공격, 패배 시 같은 스테이지 재도전 |
| 클리어 보상 | 매 클리어 골드 지급, 스테이지 최초 클리어에만 엘리프 지급, 최고 진행도와 지급 기록 저장 |
| 던전 | 4개 던전, 계정당 한 판 진행, 입장 재화 차감, 승리 보상, 패배·연결 종료 환불 |
| 2인 야추 | 매칭·취소, 주사위 굴리기·보관, 점수 선택, 예상 점수 표시, 재접속 대기와 승패 처리 |

캐릭터·몬스터·스테이지·던전의 기준값은 [JSON 데이터](OrleansGameServer/Data/)로 관리하고, 플레이어의 보유량·등급·편성·진행도는 DB에 저장합니다. 편성에서는 서브 능력치 합계의 10%를 메인에 더하며 소수점은 버립니다.

| 필드 자동 사냥 | 2인 야추 |
|---|---|
| ![필드 자동 이동·범위 공격·몬스터 체력과 피해 표시](docs/media/field-hunt.gif) | ![야추 주사위 굴리기·보관·점수 기록](docs/media/yacht-gameplay.gif) |
| 자동 이동·점프, 몬스터 추적, 범위 공격과 피해 표시 | 주사위 굴림, 보관 후 재굴림, 점수 선택 |

필드와 던전은 같은 이동·전투 규칙을 사용합니다. 좌우 이동, 점프, 아래 방향과 점프를 함께 눌러 내려가기, 발판 끝 낙하를 처리합니다. 자동 사냥은 몬스터를 찾아 접근하고, 처치하면 다음 표적을 선택합니다. 1-10은 일반 사냥 후 보스전을 진행하며, 마지막 스테이지를 클리어하면 같은 스테이지를 반복합니다.

Q 스킬은 일반 공격 피해의 20%씩 6회 공격하는 범위 스킬입니다. 재사용 대기시간은 10초이고 소모 재화는 없습니다. 자동 사냥 중에는 자동 발동하며, 수동 조작에서는 Q키나 Q버튼으로 사용합니다. 6연타와 변경된 화면은 상단 전체 영상에서 확인할 수 있습니다.

| 던전 | 입장 비용 | 클리어 보상 |
|---|---|---|
| 1·3 | 별사탕 10개 | 골드 10 |
| 2·4 | 입장권 1개 | 엘리프 10 |

별사탕은 10분마다 1개씩 최대 200개까지 충전합니다. 입장권은 한국 시간 날짜가 바뀌면 3개까지 보충하고, 이미 3개 이상이면 유지합니다. 저장된 시각으로 충전량을 계산하며 환불로 생긴 상한 초과 보유량은 차감하지 않습니다.

야추는 주사위 5개, 차례당 최대 3회 굴림, 각자 12개 점수 항목을 사용합니다. 상단 합계 55점 이상이면 보너스 40점, 야추는 50점이며 모두 1이면 70점인 규칙을 적용했습니다. 서버가 정한 눈을 Unity의 컵·주사위 연출로 보여주고, 상대 화면에도 보관한 주사위를 반영합니다.

## 핵심 구현 사례

### 1. 연결이 끊긴 던전의 정산과 환불

**문제**

입장비가 차감된 뒤 응답을 받기 전에 연결이 끊길 수 있습니다. 이때 클라이언트가 실패로 판단해 다시 입장하거나 환불하면 서버에 저장된 상태와 어긋납니다. 승리 정산과 연결 종료가 겹쳤을 때도 보상과 환불 중 하나만 확정해야 합니다.

**처리 방식과 선택 이유**

계정과 `RunId`로 입장·정산 기록을 저장했습니다. 입장 당시 지불한 비용과 클리어 보상도 기록에 남겨, 정산할 때 같은 기준을 사용합니다. 계정·지갑 행 잠금과 하나의 DB 트랜잭션 안에서 재화와 던전 상태를 함께 변경하고, 이미 끝난 판은 저장된 결과를 반환합니다.

재접속 후 `ResolveDungeon`으로 이전 연결의 미정산 기록을 확인합니다. 현재 연결에서 진행 중인 판은 유지하고, 이전 연결의 판만 환불합니다. 입장 기록이 없다면 `Canceled`를 먼저 저장합니다. 이후 같은 `RunId`의 입장이 늦게 도착해도 차감하지 않기 위한 처리입니다.

```mermaid
flowchart TD
    Resolve["재접속 후 ResolveDungeon"] --> Lookup["계정·RunId로 기록 조회"]
    Lookup -->|"기록 없음"| Cancel["Canceled 저장 / 늦은 입장 차단"]
    Lookup -->|"이미 종료"| Result["저장된 결과 반환"]
    Lookup -->|"진행 중"| Owner{"현재 연결의 판인가?"}
    Owner -->|"예"| Keep["진행 유지 / 복구 요청 거절"]
    Owner -->|"아니오"| Refund["입장 비용 환불 / Refunded 저장"]
```

<details>
<summary>핵심 코드 보기 — 종료 결과와 현재 연결 구분</summary>

```csharp
if (run.DungeonId != dungeonId)
    return new(ErrorCode.DungeonRunConflict, null);

if (run.Status is DungeonRunStatus.Cleared or DungeonRunStatus.Refunded or DungeonRunStatus.Canceled)
    return new(ErrorCode.None, DungeonSettlement.FromRun(run));


if (run.Status != DungeonRunStatus.InProgress)
    throw new InvalidDataException("잘못된 던전 진행 상태입니다.");

// 현재 연결에서 진행 중인 판은 재접속으로 남은 기록이 아니다.
if (run.ConnectionId == connectionId)
    return new(ErrorCode.DungeonAlreadyInProgress, null);
```

</details>

환불 여부는 통신 오류가 아니라 서버에 저장된 정산 결과로 판단합니다. 새 연결에서 복구 요청을 반복해도 이미 확정된 결과에는 재화를 다시 지급하지 않습니다.

관련 코드: [요청 처리](OrleansGameServer/Network/RequestDispatcher.cs#L402-L419) · [PlayerGrain](OrleansGameServer/Grains/PlayerGrain.cs#L195-L217) · [복구·정산](OrleansGameServer/Services/DungeonService.cs#L173-L301)

### 2. 뽑기 재요청의 중복 차감 방지

**문제**

뽑기는 재화 차감과 추첨, 캐릭터 지급이 함께 일어납니다. 저장은 성공했지만 응답이 유실된 경우 같은 요청을 다시 실행하면 재화가 두 번 차감되거나 다른 캐릭터가 나올 수 있습니다.

**처리 방식과 선택 이유**

TCP 패킷 ID와 별도로 요청 본문의 `DrawId`를 작업 ID로 사용합니다. 계정 행을 잠근 뒤 `(AccountId, OperationId)`로 성공 기록을 먼저 조회합니다. 기록이 있으면 잔액 검사나 새 추첨을 진행하지 않고 당시의 획득 결과를 반환합니다.

새 요청은 엘리프 차감, 캐릭터 또는 조각 지급, 뽑기 포인트 적립, 획득 기록을 하나의 트랜잭션으로 저장합니다. 선택 교환도 이 경로를 사용하며, 같은 ID로 다른 획득 유형이나 다른 교환 캐릭터를 요청하면 충돌로 처리합니다. 연결 수명과 관계없이 DB 기록으로 같은 작업을 판별하기 위해 이렇게 구성했습니다.

```mermaid
flowchart TD
    Request["뽑기·교환 요청"] --> Lock["트랜잭션 시작 / 계정 행 잠금"]
    Lock --> History{"같은 작업의 성공 기록이 있는가?"}
    History -->|"있음"| Same{"요청 내용이 같은가?"}
    Same -->|"예"| Replay["당시 획득 결과 반환"]
    Same -->|"아니오"| Conflict["요청 충돌 반환"]
    History -->|"없음"| Validate["상태·잔액 확인"]
    Validate -->|"통과"| Save["차감·지급·획득 기록 저장 / 커밋"]
    Validate -->|"실패"| Reject["오류 반환 / 획득 기록 미생성"]
```

<details>
<summary>핵심 코드 보기 — 기존 획득 결과 재사용</summary>

```csharp
CharacterAcquisition? previous = await db.CharacterAcquisitions
    .AsNoTracking()
    .SingleOrDefaultAsync(
        x => x.AccountId == accountId && x.OperationId == operationId,
        cancellationToken);

if (previous is not null)
{
    if (previous.AcquisitionType != acquisitionType || (!isDraw && previous.CharacterId != selectedCharacterId))
    {
        return new CharacterAcquisitionResult(ErrorCode.AcquisitionRequestConflict, null);
    }

    return new CharacterAcquisitionResult(ErrorCode.None, CreateAcquisitionSnapshot(previous));
}
```

</details>

성공한 작업의 재요청에는 같은 획득 결과를 반환합니다. 잔액 부족처럼 실행되지 않은 요청은 성공 기록을 남기지 않으므로, 이후 조건을 충족하면 다시 요청할 수 있습니다.

관련 코드: [요청 처리](OrleansGameServer/Network/RequestDispatcher.cs#L219-L260) · [PlayerGrain](OrleansGameServer/Grains/PlayerGrain.cs#L82-L92) · [차감·지급·중복 처리](OrleansGameServer/Services/CharacterService.cs#L204-L338)

### 3. 2인 야추의 매칭과 오래된 명령 처리

**문제**

두 참가자의 입력과 상태 조회, 재접속이 같은 게임방에 도착합니다. 화면이 갱신되기 전에 굴림 버튼을 다시 누르거나 이전 연결의 요청이 늦게 도착하면, 이미 바뀐 차례와 주사위에 명령이 적용될 수 있습니다.

**처리 방식과 선택 이유**

매칭 대기열은 `YachtMatchmakingGrain` 하나에서 관리합니다. 두 참가자가 모이면 방 ID와 참가자 소속을 기록하고 `YachtRoomGrain`을 초기화합니다. 방은 차례·주사위·점수·종료 상태를 관리하며, 굴림과 점수 선택을 순서대로 처리합니다.

명령에는 화면에서 확인한 `ExpectedVersion`을 보냅니다. 서버는 참가자와 현재 연결, 게임 상태를 확인하고 버전을 비교합니다. 버전이 다르면 `StateChanged`와 현재 상태를 반환하고, 버전과 차례가 모두 맞으면 명령을 적용한 뒤 버전을 올립니다. 이미 바뀐 게임 상태에 이전 화면의 명령이 다시 적용되는 것을 막기 위한 처리입니다.

```mermaid
sequenceDiagram
    participant C as Unity
    participant D as TCP / Dispatcher
    participant P as PlayerGrain
    participant R as YachtRoomGrain
    C->>D: 굴림 요청 / ExpectedVersion = 7
    D->>P: 연결 인증 후 요청 전달
    P->>R: 계정·현재 연결·보관 주사위 전달
    R->>R: 상태 확인 / 서버 추첨 / 버전 8
    R-->>P: 주사위 결과·보관 정보·버전 8
    P-->>D: 처리 결과
    D-->>C: TCP 응답
    C->>D: 이전 화면에서 다시 요청 / 버전 7
    D->>P: 연결 인증 후 요청 전달
    P->>R: 같은 버전의 굴림 요청
    R-->>P: StateChanged / 현재 버전 8의 상태
    P-->>D: 처리 결과
    D-->>C: TCP 응답 / 현재 상태 갱신
```

<details>
<summary>핵심 코드 보기 — 연결·버전·차례 확인</summary>

```csharp
if (_players[index].Connection != connection)
    return YachtError.StaleConnection;

if (_endReason.HasValue)
    return YachtError.Finished;

if (Status == YachtStatus.WaitingForReconnect)
    return YachtError.WaitingForReconnect;

if (expectedVersion != _version)
    return YachtError.StateChanged;

return index == CurrentPlayerIndex ? YachtError.None : YachtError.NotYourTurn;
```

</details>

주사위 난수와 점수는 서버에서 계산하고, Unity는 `GetYacht`로 조회한 상태를 표시합니다. 경기 중 연결이 끊기면 최대 30초 동안 재접속을 기다립니다. 새 연결로 복귀하면 연결 정보를 교체해 이전 연결에서 늦게 도착한 명령을 구분합니다.
