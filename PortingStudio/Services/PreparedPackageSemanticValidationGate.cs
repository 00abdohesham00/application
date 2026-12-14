namespace PortingStudio.Services;

public sealed record PreparedPackageSemanticValidationGateResult(
    PreparedPackageSemanticValidationResult Validation,
    string ReportPath);

/// <summary>
/// Runs semantic dependency validation and writes its report before the package
/// integrity manifest is created. A successful result is therefore included in
/// the manifest; callers must not create a manifest when validation has issues.
/// </summary>
public sealed class PreparedPackageSemanticValidationGate
{
    private readonly PreparedPackageSemanticValidator _validator;
    private readonly PreparedPackageSemanticValidationReportExporter _reportExporter;

    public PreparedPackageSemanticValidationGate(
        PreparedPackageSemanticValidator? validator = null,
        PreparedPackageSemanticValidationReportExporter? reportExporter = null)
    {
        _validator = validator ?? new PreparedPackageSemanticValidator();
        _reportExporter = reportExporter ?? new PreparedPackageSemanticValidationReportExporter();
    }

    public PreparedPackageSemanticValidationGateResult ValidateAndWrite(
        string packageRoot,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PreparedPackageSemanticValidationResult validation =
            _validator.Validate(packageRoot, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        string reportPath = _reportExporter.Write(packageRoot, validation, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new PreparedPackageSemanticValidationGateResult(validation, reportPath);
    }
}
