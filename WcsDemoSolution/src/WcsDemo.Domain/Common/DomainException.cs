namespace WcsDemo.Domain.Common;

/// <summary>违反领域规则时抛出。</summary>
public sealed class DomainException(string message) : Exception(message);
