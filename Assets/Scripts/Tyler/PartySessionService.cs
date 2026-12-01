using System;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Multiplayer;

public readonly struct PartyContext
{
    public PartyContext(string sessionId, string joinCode)
    {
        SessionId = sessionId;
        JoinCode = joinCode;
    }

    /// <summary>Stable session identity (use this for backend resources like the voice channel).</summary>
    public string SessionId { get; }

    /// <summary>The human-entered join code. Not a stable identity.</summary>
    public string JoinCode { get; }
}

public class PartySessionService
{
    /// <summary>Raised after a party is successfully created or joined.</summary>
    public static event Action<PartyContext> PartyJoined;

    public async Task<string> CreatePartyAsync()
    {
        await EnsureServicesReadyAsync();

        var options = new SessionOptions
        {
            MaxPlayers = 2,
            Name = "Party",
            Type = "party"
        };
        options.WithPlayerName();
        options.WithRelayNetwork();
        
        var session = await MultiplayerService.Instance.CreateSessionAsync(options);
        PartyJoined?.Invoke(new PartyContext(session.Id, session.Code));
        return session.Code;
    }

    public async Task<string> JoinPartyAsync(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Enter a session code.", nameof(code));
        }

        await EnsureServicesReadyAsync();

        var options = new JoinSessionOptions
        {
            Type = "party"
        };
        options.WithPlayerName();

        var session = await MultiplayerService.Instance.JoinSessionByCodeAsync(code.Trim(), options);
        PartyJoined?.Invoke(new PartyContext(session.Id, session.Code));
        return session.Code;
    }

    static async Task EnsureServicesReadyAsync()
    {
        if (UnityServices.State != ServicesInitializationState.Initialized)
        {
            await UnityServices.InitializeAsync();
        }

        if (!AuthenticationService.Instance.IsSignedIn)
        {
            await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }

        if (string.IsNullOrEmpty(AuthenticationService.Instance.PlayerName))
        {
            await AuthenticationService.Instance.GetPlayerNameAsync();
        }
    }
}