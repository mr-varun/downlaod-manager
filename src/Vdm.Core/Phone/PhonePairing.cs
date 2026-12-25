using System.Security.Cryptography;
using System.Text;

namespace Vdm.Core;

/// <summary>
/// Lets exactly one phone in. A one-time code is shown on the PC while its connect window is open; a phone that
/// sends it must also be allowed on the PC, and then gets a long random key. Only the key's hash is kept here.
/// </summary>
public sealed class PhonePairing
{
    public const int MaxWrongCodes = 5;
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    private const string Letters = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I/L
    private readonly object _gate = new();
    private readonly TimeSpan _codeLife;
    private string? _code, _keyHash;
    private DateTime _codeEnds;
    private int _wrong;
    private string? _askedCode;      // the code the PC is asking about right now
    private Task<bool>? _asked;
    private int _turn;

    /// <summary>Asks the person at the PC. The text is the phone's name.</summary>
    public Func<string, Task<bool>> Approve { get; set; } = _ => Task.FromResult(false);

    /// <summary>Raised with the new key's hash and the phone's name, or nulls when the phone was forgotten.</summary>
    public event Action<string?, string?>? Changed;

    public PhonePairing(string? keyHash = null, TimeSpan? codeLife = null)
    {
        _keyHash = string.IsNullOrWhiteSpace(keyHash) ? null : keyHash;
        _codeLife = codeLife ?? CodeLife;
    }

    public bool HasPhone { get { lock (_gate) return _keyHash != null; } }

    /// <summary>Makes a new code; the one before it stops working.</summary>
    public string BeginCode()
    {
        lock (_gate)
        {
            _wrong = 0;
            _codeEnds = DateTime.UtcNow + _codeLife;
            return _code = RandomNumberGenerator.GetString(Letters, 8);
        }
    }

    public void EndCode() { lock (_gate) _code = null; }

    public bool IsKnown(string? key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        lock (_gate) return _keyHash != null && Same(Hash(key), _keyHash);
    }

    public void Forget()
    {
        lock (_gate) _keyHash = null;
        Changed?.Invoke(null, null);
    }

    /// <summary>
    /// Returns the phone's new key, or null and the reason. A phone that lost its connection while the PC was asking
    /// may send the same code again: it joins the open question, and only its newest connection gets the key.
    /// </summary>
    public async Task<(string? Key, string Why)> TryPairAsync(string? code, string? phoneName)
    {
        code = (code ?? "").Trim().ToUpperInvariant();
        var name = new string((phoneName ?? "").Where(c => !char.IsControl(c)).Take(30).ToArray()).Trim();
        if (name.Length == 0) name = "Phone";
        TaskCompletionSource<bool>? question = null;
        Task<bool> answer;
        int turn;
        lock (_gate)
        {
            if (_askedCode != null)
            {
                if (!Same(code, _askedCode)) return (null, "The PC is already asking about a phone.");
                answer = _asked!;
            }
            else
            {
                if (_code == null || DateTime.UtcNow > _codeEnds) { _code = null; return (null, "The code is no longer valid. Open the connect window on the PC again."); }
                if (!Same(code, _code))
                {
                    if (++_wrong >= MaxWrongCodes) _code = null;
                    return (null, "That code is not right.");
                }
                _askedCode = _code;
                _code = null; // one use only
                question = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                answer = _asked = question.Task;
            }
            turn = ++_turn;
        }
        if (question != null)
        {
            bool yes = false;
            try { yes = await Approve(name).ConfigureAwait(false); }
            finally { lock (_gate) { _askedCode = null; _asked = null; } question.SetResult(yes); }
        }
        if (!await answer.ConfigureAwait(false)) return (null, "It was not allowed on the PC.");
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var hash = Hash(key);
        lock (_gate)
        {
            if (turn != _turn) return (null, "The phone connected again.");
            _keyHash = hash;
        }
        Changed?.Invoke(hash, name);
        return (key, "");
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    private static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
