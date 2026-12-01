using System.ComponentModel.DataAnnotations;

namespace Univalle.Emergencias.Contracts.Incidents;

public sealed record EvaluationInput(Guid RequestId, [param: Required, EnumDataType(typeof(PreliminarySeverity))] PreliminarySeverity? Severity);
public sealed record OrderInput(Guid RequestId, [param: Required, MaxLength(1000)] string Instruction);
public sealed record FireCallInput(Guid RequestId, [param: Required, MaxLength(200)] string Service, DateTimeOffset CalledAtUtc);
