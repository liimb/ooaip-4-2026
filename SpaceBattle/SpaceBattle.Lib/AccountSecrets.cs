using System.Security.Cryptography;
using System.Text;

namespace SpaceBattle.Lib;

public class AccountSecrets
{
    public string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public async Task<string> HashPasswordAsync(string password)
    {
        ValidatePassword(password);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = await Task.Run(() => Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, 32));
        return $"pbkdf2-sha256$600000${Convert.ToHexString(salt)}${Convert.ToHexString(hash)}";
    }

    public async Task<bool> VerifyPasswordAsync(string password, string encoded)
    {
        if (password == null || password.Length > 256) return false;
        var fields = encoded.Split('$');
        if (fields.Length != 4 || fields[0] != "pbkdf2-sha256" || fields[1] != "600000" ||
            fields[2].Length != 32 || fields[3].Length != 64) throw new InvalidDataException("Invalid password hash.");
        var salt = Convert.FromHexString(fields[2]);
        var expected = Convert.FromHexString(fields[3]);
        var actual = await Task.Run(() => Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, 32));
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public void ValidatePassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length is < 12 or > 256)
            throw new AccountException(400, "Password must contain 12 to 256 characters.");
    }
}
