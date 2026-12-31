using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AkmlSql.Engine.Team.Backup;

public sealed record BackupKdf(string Alg, int Iterations, string Salt);
public sealed record BackupCipher(string Alg, int ChunkSize, string NoncePrefix);
public sealed record BackupHeader(int FormatVersion, DateTimeOffset CreatedUtc, string AkmlVersion,
    int StoreSchemaVersion, string Kind, BackupKdf Kdf, BackupCipher Cipher);

/// <summary>AKMLTB01: authenticated header, ordered GCM chunks and an authenticated final chunk.</summary>
public static partial class BackupArchive
{
    public const int ChunkSize = 1_048_576;
    private static readonly byte[] Magic = "AKMLTB01"u8.ToArray();
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static BackupHeader Encrypt(Stream input, Stream output, byte[] key, byte[] salt, int iterations,
        string kind, int schema, DateTimeOffset createdUtc)
    {
        using var encrypted = BeginEncryption(output, key, salt, iterations, kind, schema, createdUtc, out var header);
        input.CopyTo(encrypted); encrypted.Complete(); return header;
    }

    private static ChunkWriter BeginEncryption(Stream output, byte[] key, byte[] salt, int iterations,
        string kind, int schema, DateTimeOffset createdUtc, out BackupHeader header)
    {
        if (key.Length != 32 || salt.Length != 16 || iterations is < 1 or > 2_000_000 || kind is not ("manual" or "scheduled"))
            throw new ArgumentException("Invalid backup encryption parameters.");
        header = new(1, createdUtc, typeof(BackupArchive).Assembly.GetName().Version?.ToString() ?? "unknown", schema, kind,
            new("PBKDF2-SHA256", iterations, Convert.ToBase64String(salt)),
            new("AES-256-GCM", ChunkSize, Convert.ToBase64String(RandomNumberGenerator.GetBytes(8))));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(header, Json);
        output.Write(Magic); WriteLength(output, bytes.Length); output.Write(bytes);
        return new ChunkWriter(output, key, Convert.FromBase64String(header.Cipher.NoncePrefix), HeaderHash(bytes));
    }

    public static BackupHeader ReadHeader(Stream input)
    {
        var magic = new byte[8]; input.ReadExactly(magic);
        if (!magic.AsSpan().SequenceEqual(Magic)) throw new InvalidDataException("Not an AKML Team backup.");
        var length = ReadLength(input);
        if (length is < 1 or > 65_536) throw new InvalidDataException("Invalid backup header.");
        var bytes = new byte[length]; input.ReadExactly(bytes);
        return ParseHeader(bytes);
    }

    /// <summary>
    /// UI test 2026-12-29, CC-3: whether the file is all there, without a passphrase. The lengths of the chunks must lead exactly
    /// to the end of the file. They are not secret, and nothing about the passphrase follows from them.
    /// </summary>
    /// <exception cref="DamagedBackupException">The header can be read and the chunks behind it are cut off or damaged.</exception>
    public static void CheckLayout(Stream input)
    {
        ReadHeader(input);
        try
        {
            for (var final = false; !final;)
            {
                var count = ReadLength(input);
                var end = input.Position + count + 16;
                final = end == input.Length;
                if (count is < 0 or > ChunkSize || end > input.Length || (!final && count != ChunkSize)) throw new DamagedBackupException();
                input.Position = end;
            }
        }
        catch (EndOfStreamException ex) { throw new DamagedBackupException(ex); }
    }

    /// <summary>What a damaged file throws. A disk that cannot be read or is full is not among them.</summary>
    private static bool IsDamage(Exception ex) =>
        ex is InvalidDataException or CryptographicException or EndOfStreamException or OverflowException or JsonException or FormatException;

    private static BackupHeader ParseHeader(byte[] bytes)
    {
        var header = JsonSerializer.Deserialize<BackupHeader>(bytes, Json) ?? throw new InvalidDataException("Missing backup header.");
        if (header.FormatVersion != 1 || header.StoreSchemaVersion < 1 || header.Kind is not ("manual" or "scheduled") ||
            string.IsNullOrEmpty(header.AkmlVersion) ||
            header.Kdf is not { Alg: "PBKDF2-SHA256", Iterations: >= 1 and <= 2_000_000, Salt: not null } ||
            header.Cipher is not { Alg: "AES-256-GCM", ChunkSize: ChunkSize, NoncePrefix: not null } ||
            Convert.FromBase64String(header.Kdf.Salt).Length != 16 || Convert.FromBase64String(header.Cipher.NoncePrefix).Length != 8)
            throw new InvalidDataException("Unsupported backup header.");
        return header;
    }

    /// <summary>Output is untrusted until this method returns: callers use a private encrypted spool, never a live store.</summary>
    /// <exception cref="DamagedBackupException">The first chunk opened, so the passphrase is right, and the rest does not.</exception>
    public static BackupHeader Decrypt(Stream input, Stream output, string passphrase)
    {
        var magic = new byte[8]; input.ReadExactly(magic);
        if (!magic.AsSpan().SequenceEqual(Magic)) throw new InvalidDataException("Not an AKML Team backup.");
        var length = ReadLength(input);
        if (length is < 1 or > 65_536) throw new InvalidDataException("Invalid backup header.");
        var bytes = new byte[length]; input.ReadExactly(bytes); var header = ParseHeader(bytes);
        var key = BackupKeyStore.DeriveKey(passphrase, Convert.FromBase64String(header.Kdf.Salt), header.Kdf.Iterations);
        var prefix = Convert.FromBase64String(header.Cipher.NoncePrefix); var hash = HeaderHash(bytes);
        var cipher = new byte[ChunkSize]; var plain = new byte[ChunkSize]; var tag = new byte[16]; uint index = 0; var opened = false;
        try
        {
            using var aes = new AesGcm(key, 16); var final = false;
            while (input.Position < input.Length)
            {
                var count = ReadLength(input);
                if (count is < 0 or > ChunkSize) throw new InvalidDataException("Invalid backup chunk.");
                input.ReadExactly(cipher.AsSpan(0, count)); input.ReadExactly(tag);
                final = input.Position == input.Length;
                try { aes.Decrypt(Nonce(prefix, index), cipher.AsSpan(0, count), tag, plain.AsSpan(0, count), Aad(hash, final)); }
                catch (AuthenticationTagMismatchException) when (index == 0)
                {
                    // Cut off right behind the first chunk, or with something behind the only one: it opens as what it was written as.
                    aes.Decrypt(Nonce(prefix, index), cipher.AsSpan(0, count), tag, plain.AsSpan(0, count), Aad(hash, !final));
                    throw new DamagedBackupException();
                }
                opened = true;
                output.Write(plain, 0, count); CryptographicOperations.ZeroMemory(plain);
                if (!final && count != ChunkSize) throw new InvalidDataException("Short non-final backup chunk.");
                if (!final) index = checked(index + 1);
            }
            if (!final) throw new InvalidDataException("Missing final backup chunk.");
            return header;
        }
        catch (Exception ex) when (opened && IsDamage(ex)) { throw new DamagedBackupException(ex); }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }

    private static byte[] HeaderHash(byte[] header) => SHA256.HashData(Magic.Concat(header).ToArray());
    private static byte[] Aad(byte[] hash, bool final) { var aad = new byte[33]; hash.CopyTo(aad, 0); aad[32] = final ? (byte)1 : (byte)0; return aad; }
    internal static byte[] Nonce(byte[] prefix, uint index) { var nonce = new byte[12]; prefix.CopyTo(nonce, 0); BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), index); return nonce; }
    private static void WriteLength(Stream output, int length) { Span<byte> size = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(size, length); output.Write(size); }
    private static int ReadLength(Stream input) { Span<byte> size = stackalloc byte[4]; input.ReadExactly(size); return BinaryPrimitives.ReadInt32BigEndian(size); }

    private sealed class ChunkWriter(Stream output, byte[] key, byte[] prefix, byte[] hash) : Stream
    {
        private readonly AesGcm _aes = new(key, 16);
        private readonly byte[] _plain = new byte[ChunkSize];
        private int _count; private uint _index; private long _length; private bool _complete;
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_complete) throw new InvalidOperationException("Backup stream is complete.");
            while (!buffer.IsEmpty)
            {
                if (_count == ChunkSize) Emit(final: false);
                var take = Math.Min(buffer.Length, ChunkSize - _count);
                buffer[..take].CopyTo(_plain.AsSpan(_count)); _count += take; _length += take; buffer = buffer[take..];
            }
        }
        private void Emit(bool final)
        {
            var cipher = new byte[_count]; var tag = new byte[16];
            _aes.Encrypt(Nonce(prefix, _index), _plain.AsSpan(0, _count), cipher, tag, Aad(hash, final));
            WriteLength(output, _count); output.Write(cipher); output.Write(tag);
            CryptographicOperations.ZeroMemory(_plain); _count = 0;
            if (!final) _index = checked(_index + 1);
        }
        public void Complete() { if (_complete) return; Emit(final: true); _complete = true; output.Flush(); }
        protected override void Dispose(bool disposing) { if (disposing) { _aes.Dispose(); CryptographicOperations.ZeroMemory(_plain); } base.Dispose(disposing); }
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => !_complete;
        public override long Length => _length; public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
