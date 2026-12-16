namespace WcsDemo.Domain.Common;

/// <summary>违反领域规则时抛出。</summary>
/// <param name="message">违反领域规则的说明信息。</param>
public sealed class DomainException(string message) : Exception(message);
