namespace WcsDemo.Contracts.Protocol.Messages;

/// <summary>心跳报文。</summary>
public sealed record HeartbeatPayload();

/// <summary>清故障复位报文。</summary>
public sealed record ClearFaultPayload();

/// <summary>主动查询设备状态报文。</summary>
public sealed record StatusQueryPayload();
