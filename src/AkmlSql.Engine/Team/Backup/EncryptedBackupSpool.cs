using System.Security.Cryptography;

namespace AkmlSql.Engine.Team.Backup;

/// <summary>Seekable ZIP scratch space. Its ephemeral key is memory-only; even the temporary master-key entry stays encrypted at rest.</summary>
internal sealed class EncryptedBackupSpool : Stream
{
    private const int Block = BackupArchive.ChunkSize;
    private readonly FileStream _file = new(Path.Combine(Path.GetTempPath(), "akml-backup-" + Guid.NewGuid().ToString("N") + ".spool"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32), _prefix = RandomNumberGenerator.GetBytes(8);
    private readonly byte[] _buffer = new byte[Block];
    private int _count; private uint _blocks; private long _length, _position, _cached = -1; private bool _sealed;
    public override bool CanRead => _sealed; public override bool CanSeek => _sealed; public override bool CanWrite => !_sealed;
    public override long Length => _length;
    public override long Position { get => _sealed ? _position : _length; set { if (!_sealed || value < 0) throw new NotSupportedException(); _position = value; } }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> data)
    {
        if (_sealed) throw new NotSupportedException();
        while (!data.IsEmpty)
        {
            var take = Math.Min(Block - _count, data.Length); data[..take].CopyTo(_buffer.AsSpan(_count));
            _count += take; _length += take; data = data[take..];
            if (_count == Block) Emit();
        }
    }
    private void Emit()
    {
        var cipher = new byte[_count]; var tag = new byte[16];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(BackupArchive.Nonce(_prefix, _blocks), _buffer.AsSpan(0, _count), cipher, tag);
        _file.Write(cipher); _file.Write(tag); _blocks = checked(_blocks + 1);
        CryptographicOperations.ZeroMemory(_buffer); _count = 0;
    }
    internal void Seal() { if (_sealed) return; if (_count > 0) Emit(); _file.Flush(); _sealed = true; _position = 0; }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> destination)
    {
        if (!_sealed) throw new NotSupportedException();
        var total = 0;
        while (!destination.IsEmpty && _position < _length)
        {
            var index = _position / Block;
            var length = (int)Math.Min(Block, _length - index * Block);
            if (_cached != index)
            {
                var cipher = new byte[length]; var tag = new byte[16];
                _file.Position = checked(index * (Block + 16L)); _file.ReadExactly(cipher); _file.ReadExactly(tag);
                using var aes = new AesGcm(_key, 16);
                aes.Decrypt(BackupArchive.Nonce(_prefix, checked((uint)index)), cipher, tag, _buffer.AsSpan(0, length));
                _cached = index;
            }
            var offset = (int)(_position % Block); var take = Math.Min(destination.Length, length - offset);
            _buffer.AsSpan(offset, take).CopyTo(destination); destination = destination[take..]; _position += take; total += take;
        }
        return total;
    }
    public override long Seek(long offset, SeekOrigin origin) { Position = checked((origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? _position : _length) + offset); return Position; }
    public override void Flush() => _file.Flush();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _file.Dispose(); CryptographicOperations.ZeroMemory(_key); CryptographicOperations.ZeroMemory(_buffer); }
        base.Dispose(disposing);
    }
}
