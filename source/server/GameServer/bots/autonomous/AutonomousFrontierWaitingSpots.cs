using System.Numerics;

namespace DOL.GS;

/// <summary>
/// One gamebot's waiting spot at a frontier porter and the spots it gave up (#418, reopened on rc.3: 34 of 57 long waits
/// had a bot outside the 500-unit boarding circle). The controller holds one per bot and calls it each turn at the porter;
/// the navmesh searches come in as delegates so the whole sequence is testable without a world.
/// <list type="bullet">
/// <item>A spot comes from the ring around the porter (AutonomousFrontierTransport.TryWaitingPoint),
/// asked from the attempt after the last one used, so a given-up spot is never handed back.</item>
/// <item>A bot that is not inside the circle, at its spot or after 30 s at the porter, gives the spot up and takes the
/// next one; after <see cref="AutonomousFrontierTransport.WaitingSpotTries"/>, or when the ring has none, its own spot on
/// the small ring beside the porter (<see cref="AutonomousFrontierTransport.TryPorterFloor"/>), which it keeps.</item>
/// <item>A gap of more than <see cref="AutonomousFrontierTransport.WaitGapMilliseconds"/> between turns (a fight, the
/// merchant walk) restarts the 30-s clock; a gap of more than <see cref="AutonomousFrontierTransport.LongWaitMilliseconds"/>
/// starts afresh (a new trip to the same porter gets the ring again).</item>
/// </list>
/// </summary>
public sealed class AutonomousFrontierWaitingSpots
{
    public delegate bool RingFinder(int firstAttempt, out Vector3 point, out int attemptUsed);
    public delegate bool FloorFinder(out Vector3 point);

    public Vector3? Spot { get; private set; }
    /// <summary>Spots given up on this trip (logged as spotMoves= on RVR_FRONTIER_WAIT_LONG).</summary>
    public int Moves { get; private set; }
    /// <summary>The ring attempt the next search starts from.</summary>
    public int NextAttempt { get; private set; }
    /// <summary>Whether <see cref="Spot"/> is the fallback beside the porter (never given up).</summary>
    public bool OnFloor { get; private set; }
    /// <summary>Since when the bot has stood at its porter outside the circle (0: not).</summary>
    public long OutsideSince { get; private set; }
    private long _lastTurn;

    public void Reset()
    {
        Spot = null;
        Moves = 0;
        NextAttempt = 0;
        OnFloor = false;
        OutsideSince = 0;
        _lastTurn = 0;
    }

    /// <summary>Called once on every turn at the porter, before anything else.</summary>
    public void BeginTurn(long now)
    {
        if (_lastTurn > 0 && now - _lastTurn > AutonomousFrontierTransport.LongWaitMilliseconds)
            Reset();
        else if (_lastTurn > 0 && now - _lastTurn > AutonomousFrontierTransport.WaitGapMilliseconds)
            OutsideSince = 0;
        _lastTurn = now;
    }

    /// <summary>
    /// Finds a spot: the ring while fewer than <see cref="AutonomousFrontierTransport.WaitingSpotTries"/> were given up,
    /// else (or when the ring has none) the floor beside the porter. False, with no spot, when neither has one.
    /// </summary>
    public bool Find(RingFinder ring, FloorFinder floor)
    {
        Spot = null;
        OnFloor = false;
        if (Moves < AutonomousFrontierTransport.WaitingSpotTries && ring(NextAttempt, out Vector3 point, out int used))
        {
            Spot = point;
            NextAttempt = used + 1;
            return true;
        }
        if (floor(out Vector3 beside))
        {
            Spot = beside;
            OnFloor = true;
            return true;
        }
        return false;
    }

    /// <summary>
    /// One turn with a spot: gives it up and finds the next when the bot can't board from it
    /// (<see cref="AutonomousFrontierTransport.GiveUpWaitingSpot"/>). True when it was given up (the new spot, if any, is
    /// <see cref="Spot"/>). The floor beside the porter is never given up; a bot farther than
    /// <see cref="AutonomousFrontierTransport.WaitingApproachRadius"/> from its porter is still walking there.
    /// </summary>
    public bool GiveUpIfOutside(bool insideCircle, bool nearPorter, bool atSpot, long now, RingFinder ring, FloorFinder floor)
    {
        if (!Spot.HasValue) return false;
        if (insideCircle || !nearPorter) OutsideSince = 0;
        else if (OutsideSince == 0) OutsideSince = now;
        if (OnFloor || !nearPorter) return false;
        if (!AutonomousFrontierTransport.GiveUpWaitingSpot(insideCircle, atSpot, OutsideSince, now)) return false;
        Moves++;
        OutsideSince = 0;
        Find(ring, floor);
        return true;
    }
}
