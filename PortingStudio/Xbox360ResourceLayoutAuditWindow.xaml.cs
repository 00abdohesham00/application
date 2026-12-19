using Microsoft.Win32;
using PortingStudio.Services;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;

namespace PortingStudio;

public partial class Xbox360ResourceLayoutAuditWindow : Window
{
    private CancellationTokenSource? _cancellation;

    public Xbox360ResourceLayoutAuditWindow() => InitializeComponent();

    private void BrowseLayout_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select a schema-v1 Xenos resource layout",
            Filter = "JSON layout (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
            LayoutBox.Text = dialog.FileName;
    }

    private void BrowsePackage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select the Xenos resource package",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
            PackageBox.Text = dialog.FileName;
    }

    private async void Audit_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null)
            return;

        string layoutPath = LayoutBox.Text.Trim();
        string packagePath = PackageBox.Text.Trim();
        if (!File.Exists(layoutPath) || !File.Exists(packagePath))
        {
            MessageBox.Show(this, "Select an existing layout JSON and package file.",
                "Inputs required", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        AuditButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ReportBox.Clear();

        try
        {
            StatusText.Text = "Validating layout and hashing the package...";
            Xbox360TextureResourcePackageVerificationReport packageReport =
                await Task.Run(
                    () => new Xbox360TextureResourcePackageVerifier().Verify(
                        layoutPath, packagePath, cancellation.Token),
                    cancellation.Token);

            if (packageReport.Layout is null)
            {
                ReportBox.Text = string.Join(Environment.NewLine, packageReport.Errors);
                StatusText.Text = "Layout or package verification failed.";
                return;
            }

            if (!packageReport.IsValid)
            {
                var rejected = new StringBuilder();
                rejected.AppendLine("Descriptor/package verification failed. Guest-layout estimates were not run against an unverified package.");
                rejected.AppendLine();
                foreach (string error in packageReport.Errors)
                    rejected.AppendLine("- " + error);
                ReportBox.Text = rejected.ToString();
                StatusText.Text = "Package verification failed. Resolve the errors before running storage assessments.";
                return;
            }

            Xbox360TextureResourceAddressAuditReport addressReport =
                await Task.Run(
                    () => new Xbox360TextureResourceAddressAuditor().Audit(
                        packageReport.Layout, cancellation.Token),
                    cancellation.Token);
            Xbox360TextureResourceStoragePlan? storagePlan = null;
            Xbox360Texture3DGuestLayoutPlan? volumeGuestPlan = null;
            if (packageReport.Layout.Dimension == Xbox360TextureResourceDimension.Texture3D)
            {
                volumeGuestPlan = await Task.Run(
                    () => new Xbox360Texture3DGuestLayoutPlanner().Plan(
                        packageReport.Layout, cancellation.Token),
                    cancellation.Token);
            }
            else
            {
                storagePlan = await Task.Run(
                    () => new Xbox360TextureResourceStoragePlanner().Plan(
                        packageReport.Layout, cancellation.Token),
                    cancellation.Token);
            }

            var output = new StringBuilder();
            output.AppendLine($"Descriptor/package validation: {(packageReport.IsValid ? "PASSED" : "FAILED")}");
            output.AppendLine($"Actual package bytes: {packageReport.ActualPackageBytes:N0}");
            output.AppendLine($"Declared package end: {packageReport.RequiredPackageBytes:N0}");
            output.AppendLine($"Package SHA-256: {packageReport.PackageSha256}");
            output.AppendLine();
            output.AppendLine($"Conservative address-upper-bound audit: {(addressReport.AllSubresourcesAssessable ? "ASSESSED" : "PARTIALLY ASSESSED")}");
            output.AppendLine($"All declared ranges cover conservative reference upper bounds: {(addressReport.AllDeclaredRangesCoverConservativeUpperBounds ? "YES" : "NO")}");
            output.AppendLine();

            foreach (Xbox360TextureSubresourceAddressAudit item in addressReport.Subresources)
            {
                output.Append($"Mip {item.MipLevel}, slice {item.ArraySlice}: ");
                if (!item.IsAssessable)
                {
                    output.AppendLine($"NOT ASSESSED — {item.Limitation}");
                }
                else
                {
                    output.AppendLine(
                        $"{(item.DeclaredRangeCoversConservativeUpperBound ? "COVERED" : "BELOW CONSERVATIVE UPPER BOUND")} — " +
                        $"declared {item.DeclaredDataBytes:N0} bytes; " +
                        $"conservative reference address upper bound {item.ConservativeAddressUpperBoundBytes:N0} bytes.");
                }
            }

            output.AppendLine();
            if (volumeGuestPlan is not null)
            {
                output.AppendLine($"Xenia 3D guest layout: {(volumeGuestPlan.IsAssessable ? "ASSESSED" : "NOT ASSESSED")}");
                if (volumeGuestPlan.IsAssessable)
                {
                    output.AppendLine(
                        $"Base region: declared {volumeGuestPlan.DeclaredBaseRegionBytes:N0} bytes; " +
                        $"reference extent {volumeGuestPlan.RequiredBaseRegionBytes:N0} bytes; " +
                        $"{(volumeGuestPlan.BaseRegionCoversReferenceExtent ? "COVERED" : "BELOW REFERENCE EXTENT")}.");
                    output.AppendLine(
                        $"Mip region: declared {volumeGuestPlan.DeclaredMipRegionBytes:N0} bytes; " +
                        $"reference extent {volumeGuestPlan.RequiredMipRegionBytes:N0} bytes; " +
                        $"{(volumeGuestPlan.MipRegionCoversReferenceExtent ? "COVERED" : "BELOW REFERENCE EXTENT")}.");
                    foreach (Xbox360Texture3DGuestMipLayout mip in volumeGuestPlan.MipLevels)
                    {
                        output.AppendLine(
                            $"3D mip {mip.MipLevel}: {mip.WidthTexels}x{mip.HeightTexels}x{mip.DepthTexels}; " +
                            $"row pitch {mip.RowPitchBytes:N0} bytes; Z stride {mip.ZSliceStrideBytes:N0} bytes; " +
                            $"depth stride {mip.ArraySliceStrideBytes:N0} bytes; " +
                            $"data extent {mip.AddressDataExtentBytes:N0} bytes; " +
                            $"mip offset {mip.RegionOffsetBytes:N0} bytes.");
                    }
                }
                else
                {
                    output.AppendLine(volumeGuestPlan.Limitation);
                }
                if (volumeGuestPlan.Warnings.Count > 0)
                {
                    output.AppendLine("3D STORAGE WARNINGS:");
                    foreach (string warning in volumeGuestPlan.Warnings)
                        output.AppendLine("- " + warning);
                }
            }
            else if (storagePlan is not null)
            {
                output.AppendLine($"Xenia guest storage-size bookkeeping: {(storagePlan.IsAssessable ? "ASSESSED" : "NOT ASSESSED")}");
                if (storagePlan.IsAssessable)
                {
                    output.AppendLine(
                        $"Base region: declared {storagePlan.DeclaredBaseRegionBytes:N0} bytes; " +
                        $"reference requirement {storagePlan.RequiredBaseRegionBytes:N0} bytes; " +
                        $"{(storagePlan.BaseRegionCoversReferenceSize ? "COVERED" : "BELOW REFERENCE SIZE")}.");
                    output.AppendLine(
                        $"Mip region: declared {storagePlan.DeclaredMipRegionBytes:N0} bytes; " +
                        $"reference requirement {storagePlan.RequiredMipRegionBytes:N0} bytes; " +
                        $"{(storagePlan.MipRegionCoversReferenceSize ? "COVERED" : "BELOW REFERENCE SIZE")}.");
                    output.AppendLine(
                        $"Descriptor pitches match the reference for every mip/slice: " +
                        $"{(storagePlan.AllDescriptorPitchesMatchReference ? "YES" : "NO")}.");
                    foreach (Xbox360TextureMipStorageExtent mip in storagePlan.MipLevels)
                    {
                        output.AppendLine(
                            $"Storage mip {mip.MipLevel}: {mip.WidthTexels}x{mip.HeightTexels} texels; " +
                            $"pitch {mip.ReferencePitchInBlocks} blocks; aligned height {mip.AlignedHeightInBlocks} blocks; " +
                            $"stored {mip.RequiredStoredBytes:N0} bytes at mip-region offset {mip.RegionOffsetBytes:N0}.");
                    }
                }
                else
                {
                    output.AppendLine(storagePlan.Limitation);
                }
                if (storagePlan.Warnings.Count > 0)
                {
                    output.AppendLine("STORAGE WARNINGS:");
                    foreach (string warning in storagePlan.Warnings)
                        output.AppendLine("- " + warning);
                }
            }

            if (packageReport.Errors.Count > 0)
            {
                output.AppendLine();
                output.AppendLine("PACKAGE ERRORS:");
                foreach (string error in packageReport.Errors)
                    output.AppendLine("- " + error);
            }
            if (addressReport.Warnings.Count > 0)
            {
                output.AppendLine();
                output.AppendLine("ADDRESS WARNINGS:");
                foreach (string warning in addressReport.Warnings)
                    output.AppendLine("- " + warning);
            }

            output.AppendLine();
            output.AppendLine("Scope: this validates descriptor/file consistency, compares subresource ranges with Xenia-reference tiled-address upper bounds, and reports separate pinned-Xenia guest storage estimates for supported non-packed layouts. These estimates are not a complete hardware allocation specification; a range below an upper bound is a screening warning, not proof of an undersized native allocation. This does not certify hardware allocation, generate XPR/XG, or validate title-specific runtime bindings.");
            ReportBox.Text = output.ToString();
            StatusText.Text = packageReport.IsValid
                ? "Audit complete. Review each subresource result and any warnings."
                : "The package does not satisfy its declared layout ranges.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "Audit cancelled.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            StatusText.Text = "Audit failed: " + ex.Message;
            ReportBox.Text = ex.ToString();
        }
        finally
        {
            _cancellation = null;
            AuditButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelling. Waiting for the current operation to stop...";
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_cancellation is null)
            return;
        e.Cancel = true;
        MessageBox.Show(this, "Cancel the active audit and wait for it to stop before closing this window.",
            "Audit is running", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null)
        {
            MessageBox.Show(this, "Cancel the active audit before closing this window.",
                "Audit is running", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Close();
    }
}
