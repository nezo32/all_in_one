using System;
using System.Security.Cryptography;
using System.Text;

namespace AllInOne.Core.Persistence;

/// <summary>Identity of the profile/slot and exact native save bytes, independent of the current room.</summary>
public sealed class SaveKey : IEquatable<SaveKey>
{
    internal string Token { get; }

    public SaveKey(string shop, byte[] digest)
    {
        if (string.IsNullOrWhiteSpace(shop)) throw new ArgumentException(nameof(shop));
        using var hash = SHA256.Create();
        if (digest == null || digest.Length != 32 || digest.AsSpan().SequenceEqual(hash.ComputeHash(Array.Empty<byte>())))
            throw new ArgumentException(nameof(digest));

        // A fixed-size suffix makes the concatenation unambiguous. Never use external names as paths.
        var encoding = new UTF8Encoding(false, true);
        int length = encoding.GetByteCount(shop);
        var input = new byte[checked(length + digest.Length)];
        encoding.GetBytes(shop, 0, shop.Length, input, 0);
        digest.CopyTo(input, length);
        Token = BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "");
    }

    public bool Equals(SaveKey? other) => Token == other?.Token;
    public override bool Equals(object? obj) => Equals(obj as SaveKey);
    public override int GetHashCode() => Token.GetHashCode();
    public static bool operator ==(SaveKey? left, SaveKey? right) => Equals(left, right);
    public static bool operator !=(SaveKey? left, SaveKey? right) => !Equals(left, right);
}
