# OrleansGameServer

**C# · .NET 10 · Microsoft Orleans 기반의 2D 자동 사냥 RPG 및 2인 야추 게임 서버입니다.**

TCP 통신부터 인증, 캐릭터 성장, 전투, 보상 정산, 매치메이킹까지 구현한 서버 개발 학습·채용 포트폴리오입니다. Unity 클라이언트는 입력과 화면 연출을 맡고, 서버는 이동·공격·주사위·승패와 재화 변경을 결정합니다.

중점적으로 다룬 문제는 **동시 요청, 응답 유실, 연결 종료가 발생해도 재화가 중복 차감되거나 보상이 중복 지급되지 않도록 처리하는 것**입니다. 트릭컬의 캐릭터 수집·성장을 참고해 시작했으며, 현재는 2D 발판 이동과 자동 사냥을 결합한 형태입니다.

이 저장소는 서버·공유 계약을 공개하는 범위입니다. Unity 프로젝트는 별도로 관리하고, 로컬 콘솔 클라이언트는 Git에서 제외합니다. 상용 게임의 공식 서버 구현은 아닙니다.

## 전체 플레이 루틴

[![로그인부터 편성·필드 사냥·뽑기·던전·2인 야추까지 이어지는 플레이](docs/media/gameplay-routine.gif)](docs/media/gameplay-routine.mp4)

**[전체 영상 보기 · MP4, 1분 19초](docs/media/gameplay-routine.mp4)** — 위 GIF는 주요 장면을 발췌한 34초 미리보기입니다.

2026-12-03 실제 테스트 서버에 연결한 Unity 플레이입니다. 새 계정의 기본 캐릭터로 시작해 **로그인 → 편성 저장 → 필드 사냥·클리어 보상 → 보상으로 1회 뽑기 → 던전 → 2인 야추**를 이어서 진행했습니다. 전체 영상은 배속 없이 촬영 순서대로 재생하며, 한글 안내는 게임 화면 밖에 표시합니다.

| 영상 위치 | 확인할 장면 |
|---|---|
| 00:00 | 로그인 후 기본 캐릭터·재화 조회 |
| 00:04 | 메인 1명·서브 2명 선택과 편성 저장 |
| 00:08 | 필드 1-1 자동 사냥, 발판 이동·범위 공격·6연타 |
| 00:28 | 첫 클리어 골드 10·엘리프 10 확인 |
| 00:34 | 엘리프 10으로 뽑기 → 수호자 조각 1개·뽑기 포인트 1점 |
| 00:40 | 던전 2 입장·자동 전투 → 입장권 1개 사용·엘리프 10 획득 |
| 00:58 | 두 Unity 클라이언트 매칭, 3D 굴림·2개 보관·재굴림·초이스 17점 기록 |

## 목차

| 구분 | 내용 |
|---|---|
| [01 서버 구조](#01-서버-구조) | 구성도, 기술 스택, 코드 진입점 |
| [02 주요 기능](#02-주요-기능) | 인증, 성장, 필드 사냥, 던전, 야추 |
| [03 동시성과 데이터 정합성](#03-동시성과-데이터-정합성) | Grain·DB의 역할, 재시도, 환불, 버퍼 수명 |

## 01 서버 구조

```mermaid
flowchart TB
    Client["Unity uGUI / 로컬 콘솔"] -->|"TCP: 바이너리 헤더 + JSON"| TCP

    subgraph Host["단일 .NET 호스트: TCP 서버 + Orleans Silo"]
        TCP["TcpServer / ClientSession"] --> Transport["PacketTransport / RequestMaterializer"]
        Transport --> Dispatcher["RequestDispatcher"]
        Dispatcher --> Auth["AccountService / SessionService"]
        Dispatcher -->|"인증된 계정 ID"| Player["PlayerGrain"]
        Dispatcher --> Ping["PingGrain"]
        Player --> Services["재화·캐릭터·스테이지·던전 서비스"]
        Player --> Combat["필드·던전 전투 상태와 계산"]
        Player --> Match["YachtMatchmakingGrain"]
        Match --> Room["YachtRoomGrain"]
        Player -->|"주사위 굴림·점수 기록"| Room
    end

    Auth --> PG[("PostgreSQL: 계정·게임 데이터")]
    Auth --> Redis[("Redis: 세션 토큰 매핑")]
    Services --> PG
```

TCP 요청을 인증한 뒤 서버 내부에서 Grain을 호출합니다. 현재 TCP 서버와 Silo는 같은 프로세스에서 실행되며 `UseLocalhostClustering()`을 사용합니다.

### 기술 스택

| 영역 | 사용 기술과 역할 |
|---|---|
| 서버 | C#, .NET 10, Microsoft Orleans 10.2.2 |
| 통신 | `TcpListener`, `System.IO.Pipelines`, 연결별 bounded `Channel<Packet>` |
| 직렬화 | `System.Text.Json` 소스 생성, 바이너리 헤더 + JSON 본문 |
| 인증 | ASP.NET Core Identity `PasswordHasher`, Redis 세션 |
| 저장소 | PostgreSQL, EF Core 10, Npgsql, EF Core Migrations |
| 공유 계약 | `Common`: `net10.0` / `netstandard2.1` 다중 대상 빌드 |
| 검증 클라이언트 | 별도 Unity 프로젝트의 uGUI·3D 주사위 연출, 로컬 콘솔 |

### 코드 리딩 가이드

| 관심사 | 시작할 코드 |
|---|---|
| 호스트·DI·Silo 구성 | [Program.cs](OrleansGameServer/Program.cs) |
| 패킷 해석·수신 버퍼 수명 | [PacketCodec.cs](Common/PacketCodec.cs), [PacketTransport.cs](OrleansGameServer/Network/PacketTransport.cs) |
| 인증 후 요청 분배 | [RequestDispatcher.cs](OrleansGameServer/Network/RequestDispatcher.cs) |
| 계정·현재 연결·토큰 | [AccountService.cs](OrleansGameServer/Services/AccountService.cs), [SessionService.cs](OrleansGameServer/Services/SessionService.cs) |
| 계정별 게임 진입점 | [PlayerGrain.cs](OrleansGameServer/Grains/PlayerGrain.cs) |
| 뽑기·교환·등급·편성 | [CharacterService.cs](OrleansGameServer/Services/CharacterService.cs) |
| 이동·사냥·보상 | [HuntMovement.cs](OrleansGameServer/Services/HuntMovement.cs), [FieldHuntCombat.cs](OrleansGameServer/Services/FieldHuntCombat.cs), [FieldHuntRewardService.cs](OrleansGameServer/Services/FieldHuntRewardService.cs) |
| 던전 입장·정산·복구 | [DungeonService.cs](OrleansGameServer/Services/DungeonService.cs) |
| 2인 매칭·게임방 | [YachtMatchmakingGrain.cs](OrleansGameServer/Grains/YachtMatchmakingGrain.cs), [YachtRoomGrain.cs](OrleansGameServer/Grains/YachtRoomGrain.cs) |
| DB 제약·스키마 이력 | [GameDbContext.cs](OrleansGameServer/Data/GameDbContext.cs), [Migrations](OrleansGameServer/Migrations/) |

## 02 주요 기능

### 계정과 세션

- 회원가입 시 입력을 검증하고 비밀번호 해시를 저장합니다. 로그인은 비밀번호 검증 후 세션을 발급합니다.
- 세션 유효기간은 7일입니다. Redis에는 원본 토큰 대신 해시와 계정 매핑을 저장합니다.
- 로그인·재접속 시 토큰을 교체하고 같은 계정의 이전 연결을 종료합니다. 로그아웃은 현재 연결과 토큰을 확인한 뒤 무효화합니다.
- 게임 요청의 계정 ID는 인증된 연결에서 결정합니다. 현재 연결과 Redis 양방향 매핑을 확인하며, 단순 조회는 만료 시간을 연장하지 않습니다.

### 캐릭터 수집·성장·편성

| 기능 | 구현 규칙 |
|---|---|
| 기본 캐릭터 | 임시 캐릭터 3종을 최초 1회 지급 |
| 1회 뽑기 | 엘리프 10개 차감, 뽑기 포인트 1점 적립 |
| 선택 교환 | 포인트 100점으로 지정 캐릭터 획득 |
| 중복 획득 | 태생 등급에 따라 조각 1·5·20개 지급 |
| 등급 올리기 | 조각·골드를 함께 차감하고 최대 5등급까지 성장 |
| 편성 | 메인 1명 + 서브 최대 2명. 서브 능력치 합계의 10%를 메인에 가산하며 소수점은 버림 |

캐릭터·몬스터·스테이지·던전 기준값은 [Data의 JSON 파일](OrleansGameServer/Data/)로 관리합니다. 플레이어의 보유량·등급·편성은 PostgreSQL에 저장합니다.

### 2D 필드 사냥과 스테이지

![범위 공격과 동시 피해 숫자를 표시한 필드 자동 사냥](docs/media/field-hunt.gif)

**2026-11-25 촬영한 실제 서버 연결 플레이(20초)**입니다. 자동 이동·점프와 몬스터의 돌진, 범위 공격으로 여러 몬스터의 체력이 함께 줄고 피해 숫자가 동시에 떠오르는 장면을 보여 줍니다. 촬영 장면에서는 최대 6마리를 함께 타격하고 1-1을 클리어한 뒤 1-2로 넘어갑니다. 체력·실제 피해량·공격자는 서버 응답을 기준으로 표시하며, 같은 타격을 중복으로 재생하지 않습니다. 이후 추가한 6연타 스킬과 맵 가림을 줄인 UI는 이 GIF에 포함되지 않습니다.

- 1챕터는 **1-1부터 1-10까지**입니다. 일반 몬스터 10~20마리가 필드에 함께 등장하고, 1-10은 일반 사냥 후 보스전을 진행합니다.
- 수동 좌우 이동, 점프, 아래 방향 + 점프, 발판 끝 낙하와 착지를 처리합니다. 자동 사냥은 표적 탐색·접근·공격·다음 표적 이동을 수행합니다.
- 필드·던전에서 **일반 공격 피해의 20%씩 6연타**하는 범위 스킬을 사용합니다. 재사용 대기시간은 10초이며 소모 재화는 없습니다. 자동 사냥 중에는 자동으로, 수동 조작 중에는 Q키·Q버튼으로 발동합니다. 시전 시 일반 공격 범위 안에 있던 몬스터 각각을 대상으로 하며, 매 타격 시 생존·사거리 조건을 다시 확인합니다. 피해 숫자는 몬스터별로 쌓아 잠시 선명하게 유지한 뒤 위로 이동하며 사라집니다.
- 몬스터도 배회·추적·발판 이동을 하며, 접촉 피해와 피격 보호 시간으로 전투를 진행합니다. 위치·사거리·공격 간격·체력·승패를 서버에서 계산합니다.
- 패배하면 같은 스테이지를 다시 시작하고, 마지막 1-10을 클리어하면 1-10을 반복합니다.
- **매 클리어 골드, 스테이지 최초 클리어에만 엘리프**를 지급합니다. 최고 클리어와 보상 기록을 DB에 저장해 재로그인 후에도 조회합니다.

기존 단일 전투 스테이지 3개와 1챕터 필드 사냥은 별도 기능이며 진행도도 구분하여 저장합니다.

### 던전 입장·보상·환불

| 던전 | 입장 비용 | 클리어 보상 |
|---|---|---|
| 1·3 | 별사탕 10개 | 골드 10 |
| 2·4 | 입장권 1개 | 엘리프 10 |

던전도 여러 몬스터를 대상으로 이동·공격·접촉 피해를 계산합니다. 계정당 진행 중인 던전은 하나이며, 실패하거나 서버가 연결 종료를 처리하면 저장된 입장 비용을 환불합니다. 승리 정산과 연결 종료 처리가 경쟁하더라도 보상과 환불이 함께 지급되지 않도록 합니다.

별사탕은 10분마다 1개씩 최대 200개까지 자동 충전합니다. 입장권은 한국 시간 날짜가 바뀌면 3개까지 보충하며, 이미 3개 이상이면 보유량을 유지합니다. 조회·정산 시 저장된 시각을 기준으로 계산하며, 환불로 생긴 상한 초과 보유량은 깎지 않습니다.

### 정확히 2명이 참여하는 야추

![야추 3D 주사위 굴리기·보관·점수 기록 실제 플레이](docs/media/yacht-gameplay.gif)

실제 서버에서 Unity 클라이언트 2개를 매칭한 뒤 촬영한 약 20초 플레이입니다. 3D 주사위 굴리기 → 2개 보관 후 재굴림 → 초이스 25점 기록을 보여 줍니다.

- 대기열에서 두 참가자를 연결하고 방 하나를 배정합니다. `YachtRoomGrain`이 차례·굴림·보관·점수·종료 상태를 관리합니다.
- 주사위 5개, 차례당 최대 3회 굴림, 각자 12개 점수 칸을 사용합니다. 서버가 난수와 점수를 결정하고 Unity는 그 결과로 컵·주사위 연출을 재생합니다.
- 보관한 주사위는 상대 화면에서도 고정하고, 점수판은 한국어 항목명과 기록 전 예상 점수를 표시합니다.
- 커스텀 점수 규칙을 사용합니다. 상단 55점 이상이면 보너스 40점, 야추는 50점이며 모두 1이면 70점입니다.
- 연결 종료 시 최대 30초 동안 재접속을 기다립니다. 오래된 연결·상대 차례 입력·중복 버전의 명령을 거부합니다.
- 화면은 `GetYacht` 요청으로 현재 상태를 조회합니다. 상태 전달은 폴링 방식입니다.

## 03 동시성과 데이터 정합성

### Grain과 DB가 각각 보호하는 범위

`PlayerGrain`은 계정별 게임 호출을, `YachtRoomGrain`은 방별 명령을 기본 비재진입 방식으로 처리합니다. 야추 타이머는 `Interleave = false`로 등록해 상태 변경과 교차하지 않게 합니다.

재화와 영구 기록은 서비스에서 **행 잠금 + DB 트랜잭션 + 유일성·외래 키·CHECK 제약**으로 보호합니다. `DbContext`는 호출별로 생성하며 재화 잔액을 Grain 필드나 Redis에 캐시하지 않습니다. Grain의 순차 실행과 DB의 영속 데이터 보호를 함께 사용합니다.

| 처리 대상 | 중복·경쟁 처리 방법 |
|---|---|
| 뽑기·교환 | 계정과 `OperationId`로 성공 기록 조회. 같은 작업은 저장 결과를 반환하고 다시 차감하지 않음 |
| 등급 올리기 | 요청의 예상 현재 등급과 저장된 등급을 비교. 이전 등급의 중복 요청 거부 |
| 편성 변경 | 예상 편성 버전 확인, 캐릭터 소유권·중복 배치 검증 |
| 단일 전투 | `OperationId`별 결과 저장, 서버 전투 간격 제한 |
| 필드 클리어 | `(AccountId, HuntId, AttemptNumber)` 보상 기록과 최초 클리어 유일성 제약으로 중복 지급 방지 |
| 던전 | 계정·`RunId`별 상태와 입장 비용 저장, 활성 던전 유일성 제약 |
| 야추 | 참가자·현재 연결·차례·예상 게임 버전 확인 |

비용 차감·획득 결과·진행도·보상 기록 중 함께 성공해야 하는 변경은 같은 트랜잭션에 묶습니다. 커밋 전 실패는 전체 변경을 롤백합니다. 커밋 결과나 응답을 받지 못한 경우에는 실패로 단정하지 않고, 해당 기능의 저장 결과나 현재 상태를 다시 조회합니다. TCP 패킷 ID는 요청과 응답을 대응시키는 값이며, 위 기능별 중복 처리 키와 구분합니다.

### 응답을 받지 못한 던전의 복구

`ResolveDungeon`은 클라이언트가 입장 결과를 확신하지 못할 때 사용하는 복구 요청입니다.

| 서버에 저장된 상태 | 복구 결과 |
|---|---|
| 입장 기록 없음 | `Canceled` 기록 생성. 같은 `RunId`의 늦은 입장은 차단하고 차감·보상·환불 모두 0 |
| 현재 연결에서 진행 중 | `DungeonAlreadyInProgress` 반환. 환불하지 않고 진행 상태 유지 |
| 이전 연결에서 진행 중 | 저장된 입장 비용을 한 번 환불하고 종료 |
| 이미 클리어·환불·취소 | 확정된 결과를 반환하며 재화를 다시 변경하지 않음 |

TCP 오류만으로 환불이 끝났다고 판단하지 않습니다. Unity는 로그인 후 미확정 결과를 서버에 조회하여 복구합니다.

### TCP 수신 메모리의 수명

패킷은 24바이트 헤더와 JSON 본문으로 구성하며 최대 크기는 1 MiB입니다. 길이·버전·프로토콜·ID를 검증하고 분할 수신과 여러 패킷의 연속 수신을 처리합니다.

`PacketView`는 파이프 버퍼를 참조하므로 `PipeReader.AdvanceTo()` 전에 JSON을 독립 객체로 변환합니다. 이후에 비동기 서비스·Grain 호출을 시작합니다. 불필요한 전체 배열 복사를 줄이되 완전한 제로카피로 설명하지 않습니다. 송신 대기 큐는 연결당 최대 256개로 제한합니다.
