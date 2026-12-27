using System.Numerics;
using System.Security.Cryptography;

namespace DeyttConnect.Windows.Services;

/// <summary>Pure-managed RFC 8032 Ed25519 detached signature verifier.</summary>
internal static class Ed25519Verifier
{
    private static readonly BigInteger P = (BigInteger.One << 255) - 19;
    private static readonly BigInteger L =
        (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493");
    private static readonly BigInteger D = Mod(-121665 * ModInverse(121666));
    private static readonly BigInteger TwoD = Mod(2 * D);
    private static readonly BigInteger SqrtM1 = BigInteger.ModPow(2, (P - 1) / 4, P);
    private static readonly BigInteger ExpPMinus5Div8 = (P - 5) / 8;

    private static readonly Point BasePoint = CreateBasePoint();

    private readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);

    private static readonly Point Identity = new(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);

    public static bool Verify(
        ReadOnlySpan<byte> message,
        ReadOnlySpan<byte> signature,
        ReadOnlySpan<byte> publicKey)
    {
        if (publicKey.Length != 32 || signature.Length != 64)
            return false;

        var sBytes = signature[32..];
        var s = new BigInteger(sBytes, isUnsigned: true, isBigEndian: false);
        if (s >= L)
            return false;

        if (!TryDecodePoint(signature[..32], out var rPoint))
            return false;
        if (!TryDecodePoint(publicKey, out var aPoint))
            return false;

        var hashInput = new byte[64 + message.Length];
        signature[..32].CopyTo(hashInput.AsSpan(0, 32));
        publicKey.CopyTo(hashInput.AsSpan(32, 32));
        message.CopyTo(hashInput.AsSpan(64));
        var h = SHA512.HashData(hashInput);
        var k = new BigInteger(h, isUnsigned: true, isBigEndian: false) % L;

        var left = ScalarMultiply(BasePoint, s);
        var right = Add(rPoint, ScalarMultiply(aPoint, k));
        return Mod(left.X * right.Z - right.X * left.Z).IsZero &&
               Mod(left.Y * right.Z - right.Y * left.Z).IsZero;
    }

    private static Point CreateBasePoint()
    {
        var y = Mod(4 * ModInverse(5));
        var bytes = new byte[32];
        y.TryWriteBytes(bytes, out _, isUnsigned: true, isBigEndian: false);
        if (!TryDecodePoint(bytes, out var point))
            throw new CryptographicException("Failed to initialize Ed25519 base point.");
        return point;
    }

    private static bool TryDecodePoint(ReadOnlySpan<byte> encoded, out Point point)
    {
        point = Identity;
        if (encoded.Length != 32)
            return false;

        Span<byte> yBytes = stackalloc byte[32];
        encoded.CopyTo(yBytes);
        var xSign = (yBytes[31] >> 7) & 1;
        yBytes[31] &= 0x7F;

        var y = new BigInteger(yBytes, isUnsigned: true, isBigEndian: false);
        if (y >= P)
            return false;

        var y2 = Mod(y * y);
        var u = Mod(y2 - 1);
        var v = Mod(D * y2 + 1);
        var v3 = Mod(v * v * v);
        var v7 = Mod(v3 * v3 * v);
        var x = Mod(u * v3 * BigInteger.ModPow(Mod(u * v7), ExpPMinus5Div8, P));

        var vx2 = Mod(v * x * x);
        if (vx2 != u)
        {
            if (vx2 == Mod(-u))
                x = Mod(x * SqrtM1);
            else
                return false;
        }

        if (x.IsZero && xSign == 1)
            return false;
        if ((x.IsEven ? 0 : 1) != xSign)
            x = P - x;

        point = new Point(x, y, BigInteger.One, Mod(x * y));
        return true;
    }

    private static Point Add(in Point p1, in Point p2)
    {
        var a = Mod((p1.Y - p1.X) * (p2.Y - p2.X));
        var b = Mod((p1.Y + p1.X) * (p2.Y + p2.X));
        var c = Mod(p1.T * TwoD * p2.T);
        var d = Mod(p1.Z * 2 * p2.Z);
        var e = Mod(b - a);
        var f = Mod(d - c);
        var g = Mod(d + c);
        var h = Mod(b + a);
        return new Point(Mod(e * f), Mod(g * h), Mod(f * g), Mod(e * h));
    }

    private static Point ScalarMultiply(Point point, BigInteger scalar)
    {
        var result = Identity;
        var addend = point;
        while (!scalar.IsZero)
        {
            if (!scalar.IsEven)
                result = Add(result, addend);
            addend = Add(addend, addend);
            scalar >>= 1;
        }
        return result;
    }

    private static BigInteger Mod(BigInteger value)
    {
        var r = value % P;
        return r.Sign < 0 ? r + P : r;
    }

    private static BigInteger ModInverse(BigInteger value) =>
        BigInteger.ModPow(Mod(value), P - 2, P);
}
