namespace PortingStudio.Core;

public enum Severity { Info = 0, Warning = 1, Error = 2 }

public sealed record ValidationFinding(string RuleId, Severity Severity, string Location, string Message);

public sealed class ValidationReport
{
    private readonly List<ValidationFinding> _f = new();
    public IReadOnlyList<ValidationFinding> Findings => _f;
    public bool IsValid => !_f.Any(x => x.Severity == Severity.Error);
    public int ErrorCount => _f.Count(x => x.Severity == Severity.Error);
    public int WarningCount => _f.Count(x => x.Severity == Severity.Warning);
    public void Add(string rule, Severity sev, string location, string message) => _f.Add(new ValidationFinding(rule, sev, location, message));
    public void Error(string rule, string location, string message) => Add(rule, Severity.Error, location, message);
    public void Warn(string rule, string location, string message) => Add(rule, Severity.Warning, location, message);
    public bool Has(string rule) => _f.Any(x => x.RuleId == rule);
    public void Merge(ValidationReport other) => _f.AddRange(other._f);
}
