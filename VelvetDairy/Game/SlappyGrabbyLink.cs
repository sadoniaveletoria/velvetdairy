using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Ipc;

namespace VelvetDairy.Game;

/// <summary>
/// Plays Slappy &amp; Grabby's animations during hand milking, through its public plugin API (gates named "GrabbySlappy.").
/// A bull being hand-milked gets a stroke in the farmer's right hand (Dps.Live); a cow gets their Milk squeeze once Slappy &amp;
/// Grabby has a gate for it (Milk.Live, asked for). Only between Slappy &amp; Grabby pairs: Slappy &amp; Grabby asks the other
/// player itself (its own consent), and leaves out Lalafell. Nothing of Slappy &amp; Grabby's code is used here, only its gates.
/// Every call is on the framework thread; while Slappy &amp; Grabby isn't installed (or is off) nothing happens.
/// </summary>
public sealed class SlappyGrabbyLink
{
    // Dps.Live spots: 0 pussy, 1 butthole, 2 mouth, 3 left hand, 4 right hand, 5 breasts
    public const int RightHand = 4;

    private readonly ICallGateSubscriber<int> apiVersion;
    private readonly ICallGateSubscriber<bool> isEnabled;
    private readonly ICallGateSubscriber<bool> dpsOn;
    private readonly ICallGateSubscriber<int, int, bool, bool, string> liveStart;   // (partner index, spot, receive, ask) -> why not, or ""
    private readonly ICallGateSubscriber<int, int, bool, bool> liveEnd;             // (partner index, spot, receive) -> ended
    private readonly ICallGateSubscriber<List<(int, int, int, bool)>> livePairs;   // every one going with you in it: (giver, receiver, spot, mine)
    // Their Milk squeeze, when it has a gate (asked for: Milk.Live.Start(partner, sides, ask) -> why not, or ""; Milk.Live.End(partner))
    private readonly ICallGateSubscriber<int, int, bool, string> milkStart;
    private readonly ICallGateSubscriber<int, bool> milkEnd;

    public SlappyGrabbyLink()
    {
        var pi = Plugin.PluginInterface;
        apiVersion = pi.GetIpcSubscriber<int>("GrabbySlappy.Api.Version");
        isEnabled = pi.GetIpcSubscriber<bool>("GrabbySlappy.IsEnabled");
        dpsOn = pi.GetIpcSubscriber<bool>("GrabbySlappy.Dps.IsOn");
        liveStart = pi.GetIpcSubscriber<int, int, bool, bool, string>("GrabbySlappy.Dps.Live.Start");
        liveEnd = pi.GetIpcSubscriber<int, int, bool, bool>("GrabbySlappy.Dps.Live.End");
        livePairs = pi.GetIpcSubscriber<List<(int, int, int, bool)>>("GrabbySlappy.Dps.Live.Pairs");
        milkStart = pi.GetIpcSubscriber<int, int, bool, string>("GrabbySlappy.Milk.Live.Start");
        milkEnd = pi.GetIpcSubscriber<int, bool>("GrabbySlappy.Milk.Live.End");
    }

    /// <summary>Its custom repository (for the "Works with" list and the helper notice).</summary>
    public const string Repo = "https://raw.githubusercontent.com/CandyAppleUwU/SlappyGrabby/main/repo.json";
    public const string Page = "https://github.com/CandyAppleUwU/SlappyGrabby";

    /// <summary>Slappy &amp; Grabby is installed and loaded (a version with the plugin API we use).</summary>
    public bool Installed => Try(() => apiVersion.InvokeFunc() >= 2, false);

    /// <summary>Switched on in Slappy &amp; Grabby (its own setting).</summary>
    public bool Enabled => Try(() => isEnabled.InvokeFunc(), false);

    /// <summary>Its DPS is on (needed for the stroke).</summary>
    public bool DpsOn => Try(() => dpsOn.InvokeFunc(), false);

    /// <summary>Slappy &amp; Grabby is installed, switched on, with its DPS on.</summary>
    public bool Available => Try(() => apiVersion.InvokeFunc() >= 2 && isEnabled.InvokeFunc() && dpsOn.InvokeFunc(), false);

    /// <summary>Their Milk squeeze can be started (it has a gate yet).</summary>
    public bool HasMilk => milkStart.HasFunction;

    /// <summary>A bull: your shaft in the farmer's right hand. Why not, or "" (started, or the farmer is being asked).</summary>
    public string StartStroke(int farmer) => Try(() => liveStart.InvokeFunc(farmer, RightHand, false, true), "Slappy & Grabby didn't answer.");

    /// <summary>Is one of Slappy &amp; Grabby's going right now between you and the character at that object table index?</summary>
    public bool LiveWith(int other) => other > 0 && Try(() => livePairs.InvokeFunc().Any(p => p.Item1 == other || p.Item2 == other), false);

    /// <summary>
    /// Is the character at that index stroking you in Slappy &amp; Grabby right now (your shaft in their hand, started by
    /// either of you, any way)? That's a hand milking of your seed by itself: no emote needed.
    /// </summary>
    public bool StrokedBy(int other) => other > 0 && Try(() => livePairs.InvokeFunc().Any(p =>
        // Only yours in their hand (you give, they receive at a hand). Theirs in your hand is you stroking them: that milks them, not you
        p.Item3 is 3 or RightHand && p.Item1 == 0 && p.Item2 == other), false);

    public void EndStroke(int farmer) => Try(() => liveEnd.InvokeFunc(farmer, RightHand, false), false);

    // Dps.Live spots that are holes
    public const int Pussy = 0, Butthole = 1;

    /// <summary>
    /// Who's inside whom right now, between you and the character at that index: in a pussy, or in a butthole when the one
    /// receiving has no pussy (theirNoPussy / myNoPussy, from Corruption). Null when neither: no shaft in a hole that counts.
    /// </summary>
    public (bool IBreed, bool TheyBreed)? Inside(int other, bool theirNoPussy, bool myNoPussy)
    {
        if (other <= 0) return null;
        var pairs = Try(() => livePairs.InvokeFunc(), new List<(int, int, int, bool)>());
        bool Counts(int spot, bool noPussy) => spot == Pussy || (spot == Butthole && noPussy);
        var mine = pairs.Any(p => p.Item1 == 0 && p.Item2 == other && Counts(p.Item3, theirNoPussy));
        var theirs = pairs.Any(p => p.Item1 == other && p.Item2 == 0 && Counts(p.Item3, myNoPussy));
        return mine || theirs ? (mine, theirs) : null;
    }

    /// <summary>
    /// The farmer's side: you start stroking a bull (their shaft into your right hand). It's your own idea, so Slappy &amp;
    /// Grabby asks the bull itself unless they allow you. Why not, or "" (started, or the bull is being asked).
    /// </summary>
    public string StartStrokingBull(int bull) => Try(() => liveStart.InvokeFunc(bull, RightHand, true, false), "Slappy & Grabby didn't answer.");

    public void EndStrokingBull(int bull) => Try(() => liveEnd.InvokeFunc(bull, RightHand, true), false);

    /// <summary>A cow: the farmer's hands milk both breasts. Why not, or "" (started, or asked).</summary>
    public string StartMilk(int farmer) => HasMilk ? Try(() => milkStart.InvokeFunc(farmer, 3, true), "Slappy & Grabby didn't answer.") : "Slappy & Grabby has no milking for other plugins yet.";

    /// <summary>
    /// Ends every one going between you and the other character where the cow's body is in the farmer's hands, whoever
    /// started it (a cow can start it themselves with Give). iAmCow: you're the one being milked (you give, they receive);
    /// otherwise you're the farmer (they give, you receive). Also ends their Milk squeeze. Returns how many ended.
    /// </summary>
    public int EndMilkingWith(int other, bool iAmCow)
    {
        if (other <= 0) return 0;
        var pairs = Try(() => livePairs.InvokeFunc(), new List<(int, int, int, bool)>());
        var n = 0;
        foreach (var p in pairs)
        {
            var match = iAmCow ? p.Item1 == 0 && p.Item2 == other : p.Item1 == other && p.Item2 == 0;
            if (match && Try(() => liveEnd.InvokeFunc(other, p.Item3, !iAmCow), false)) n++;
        }

        EndMilk(other);
        return n;
    }

    public void EndMilk(int farmer)
    {
        if (milkEnd.HasFunction) Try(() => milkEnd.InvokeFunc(farmer), false);
    }

    private static T Try<T>(Func<T> f, T otherwise)
    {
        try { return f(); }
        catch { return otherwise; }   // not installed, an older version, or it failed: as if it weren't there
    }
}
