using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PortingStudio.Services;

string root = Path.Combine(Path.GetTempPath(), "Ps4PkgFingerprint-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    string path = Path.Combine(root, "fingerprint.pkg");
    byte[] first = Encoding.ASCII.GetBytes("plain metadata bytes");
    byte[] encrypted = Encoding.ASCII.GetBytes("encrypted bytes are hashed verbatim");
    byte[] bytes = BuildPkg((0x1000u, 0u, first), (0x9999u, 0x80000000u, encrypted));
    File.WriteAllBytes(path, bytes);

    Ps4PkgFingerprintReport report = new Ps4PkgEntryFingerprintService().Fingerprint(path);
    if (report.EntryCount != 2 || report.EncryptedEntryCount != 1 ||
        report.BytesHashed != first.Length + encrypted.Length)
        throw new Exception("PKG fingerprint summary counts are incorrect.");
    if (report.Entries[0].RawPayloadSha256 != Convert.ToHexString(SHA256.HashData(first)) ||
        report.Entries[1].RawPayloadSha256 != Convert.ToHexString(SHA256.HashData(encrypted)) ||
        !report.Entries[1].IsEncrypted)
        throw new Exception("PKG raw entry fingerprints or encryption flags are incorrect.");
    if (report.Limitations.Count < 3)
        throw new Exception("Fingerprint report must state its security and compatibility limitations.");

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    bool cancellationObserved = false;
    try { new Ps4PkgEntryFingerprintService().Fingerprint(path, cancelled.Token); }
    catch (OperationCanceledException) { cancellationObserved = true; }
    if (!cancellationObserved)
        throw new Exception("Pre-cancelled PKG fingerprinting must stop immediately.");

    string malformed = Path.Combine(root, "bad-range.pkg");
    byte[] invalid = BuildPkg((0x1000u, 0u, first));
    BinaryPrimitives.WriteUInt32BigEndian(invalid.AsSpan(0x5A0 + 0x10), uint.MaxValue);
    File.WriteAllBytes(malformed, invalid);
    bool malformedRejected = false;
    try { new Ps4PkgEntryFingerprintService().Fingerprint(malformed); }
    catch (InvalidDataException) { malformedRejected = true; }
    if (!malformedRejected)
        throw new Exception("PKG fingerprinting must reject invalid payload ranges.");

    Console.WriteLine("PS4 PKG raw-entry fingerprint checks passed.");
}
finally
{
    Directory.Delete(root, recursive: true);
}

static byte[] BuildPkg(params (uint Id, uint Flags, byte[] Payload)[] entries)
{
    const int header = 0x5A0;
    const int recordSize = 0x20;
    int payloadStart = checked(header + entries.Length * recordSize);
    int total = checked(payloadStart + entries.Sum(entry => entry.Payload.Length));
    byte[] data = new byte[total];
    data[0] = 0x7F; data[1] = (byte)'C'; data[2] = (byte)'N'; data[3] = (byte)'T';
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x0C), (uint)entries.Length);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x10), (uint)entries.Length);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x16), checked((ushort)entries.Length));
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x18), header);
    Encoding.ASCII.GetBytes("UP0000-CUSA00001_00-EXAMPLE000000001").CopyTo(data, 0x40);
    BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(0x430), (ulong)data.Length);
    int offset = payloadStart;
    for (int i = 0; i < entries.Length; i++)
    {
        int record = header + i * recordSize;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(record), entries[i].Id);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(record + 8), entries[i].Flags);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(record + 0x10), (uint)offset);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(record + 0x14), (uint)entries[i].Payload.Length);
        entries[i].Payload.CopyTo(data, offset);
        offset += entries[i].Payload.Length;
    }
    return data;
}
