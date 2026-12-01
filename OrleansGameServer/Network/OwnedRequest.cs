using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Networking;

// 수신 파이프와 수명이 분리된 요청이다. 비밀번호·토큰이 포함되므로 전체 객체를 로그로 남기지 않는다.
internal abstract record OwnedRequest(Guid Id, Protocol Protocol);

internal record OwnedRequest<TRequest>(Guid Id, Protocol Protocol, TRequest Payload) : OwnedRequest(Id, Protocol) where TRequest : Common.Protocol.IRequest;
