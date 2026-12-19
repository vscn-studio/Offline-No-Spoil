using System.Collections;
using System.Reflection;
using Vintagestory.API.MathTools;

namespace VSCNStudio.OfflineNoSpoil;

/// <summary>Optional KenigVovan Claims integration. Bound after the other server mod has started.</summary>
internal sealed class ClaimsModProvider(Func<object?> getApi, Func<ClaimsOptions> options) : IClaimProvider
{
    private object? api;
    private Bindings? bindings;
    private readonly Dictionary<object, ClaimAccess> tickCache = new(ReferenceEqualityComparer.Instance);

    internal void ClearCache() => tickCache.Clear();

    public ClaimAccess GetClaim(BlockPos position, int maxPrincipals)
    {
        api ??= getApi() ?? throw new InvalidOperationException("Claims API is not ready.");
        bindings ??= new Bindings(api.GetType());
        object?[] plotArgs = [position, null];
        if (!(bool)bindings.GetPlot.Invoke(api, plotArgs)!) return new(ClaimKind.Unclaimed);
        object plot = plotArgs[1] ?? throw new InvalidOperationException("Missing Claims plot.");
        object?[] subArgs = [position.X, position.Y, position.Z, null];
        object? sub = (bool)bindings.GetSubPlot.Invoke(((dynamic)api).Data, subArgs)!
            ? subArgs[3] ?? throw new InvalidOperationException("Missing Claims subplot.")
            : null;

        // Many containers can share one plot. Never reuse its result for a nested subplot.
        object key = sub ?? plot;
        if (tickCache.TryGetValue(key, out var cached)) return cached;
        var result = bindings.Describe(api, plot, sub, options(), maxPrincipals);
        if (tickCache.Count < 256) tickCache[key] = result;
        return result;
    }

    // Keep external types out of the mod's assembly references. The two out parameters
    // and static permission methods need their exact runtime types from Claims.
    private sealed class Bindings
    {
        internal readonly MethodInfo GetPlot;
        internal readonly MethodInfo GetSubPlot;
        private readonly MethodInfo canUse;
        private readonly MethodInfo decideSubPlot;
        private readonly MethodInfo areAllied;
        private readonly object use;
        private readonly object stranger;
        private readonly object citizen;
        private readonly object comrade;
        private readonly object ally;

        internal Bindings(Type api)
        {
            Type TypeOf(string name) => api.Assembly.GetType("claims.src." + name, true)!;
            static MethodInfo Method(Type type, string name) =>
                type.GetMethod(name) ?? throw new MissingMethodException(type.FullName, name);

            GetPlot = Method(api, "TryGetPlotAt");
            GetSubPlot = Method(TypeOf("DataStorage"), "TryGetSubPlotAt");
            canUse = Method(TypeOf("events.OnBlockAction"), "canBlockUseWithOutCacheUpdate");
            decideSubPlot = Method(TypeOf("subplots.SubPlotAccess"), "Decide");
            areAllied = Method(TypeOf("part.structure.Relations"), "AreAllied");
            var parameters = Method(TypeOf("perms.PermsHandler"), "getPerm").GetParameters();
            use = Enum.Parse(parameters[1].ParameterType, "USE_PERM");
            stranger = Enum.Parse(parameters[0].ParameterType, "STRANGER");
            citizen = Enum.Parse(parameters[0].ParameterType, "CITIZEN");
            comrade = Enum.Parse(parameters[0].ParameterType, "COMRADE");
            ally = Enum.Parse(parameters[0].ParameterType, "ALLY");
        }

        internal ClaimAccess Describe(dynamic api, dynamic plot, dynamic? sub, ClaimsOptions settings, int limit)
        {
            if (sub is not null && !settings.ProtectSubPlots) return new(ClaimKind.Unprotected);
            dynamic permissions = sub is not null ? sub.PermsHandler : plot.getPermsHandler();
            bool Grants(object role) => permissions.getPerm((dynamic)role, (dynamic)use);

            if (Grants(stranger))
                return new(settings.ProtectPublicPlots ? ClaimKind.Public : ClaimKind.Unprotected);
            if (settings.ProtectionMode == "LastOpener") return new(ClaimKind.LastOpener);
            if (settings.ProtectionMode == "WhenUnattended") return new(ClaimKind.WhenUnattended);

            // Collect only potential grantees, including offline members. Claims makes
            // the final decision, so a denied subgroup cannot inherit a city grant.
            dynamic? city = sub is not null ? sub.City : plot.getCity();
            dynamic? owner = sub is not null ? sub.Owner : plot.getPlotOwner();
            dynamic? group = sub is not null ? sub.Group : plot.getPlotGroup();
            var candidates = new HashSet<object>();
            bool Add(IEnumerable members)
            {
                foreach (object player in members)
                {
                    candidates.Add(player);
                    if (candidates.Count > limit) return false;
                }
                return true;
            }

            if (owner is not null) candidates.Add(owner);
            if (city?.getMayor() is object mayor) candidates.Add(mayor);
            if (candidates.Count > limit ||
                (sub is not null && !Add(sub.Members)) ||
                (group is not null && (bool)group.PermsHandler.getPerm((dynamic)citizen, (dynamic)use) && !Add(group.PlayersList)) ||
                (owner is not null && Grants(comrade) && !Add(owner.Friends)) ||
                (city is not null && Grants(citizen) && !Add(city.getCityCitizens())))
                return new(ClaimKind.TooManyPrincipals);

            if (settings.IncludeAllies && city?.Alliance is object alliance && Grants(ally))
            {
                // Alliances can declare friendship in either direction.
                foreach (dynamic other in api.GetAllAlliances())
                {
                    if (!(bool)areAllied.Invoke(null, [alliance, other])!) continue;
                    foreach (dynamic memberCity in other.Cities)
                    {
                        if (memberCity.Equals(city)) continue;
                        if (!Add(memberCity.getCityCitizens())) return new(ClaimKind.TooManyPrincipals);
                    }
                }
            }

            var users = new List<string>();
            foreach (object player in candidates)
            {
                bool? decision = sub is null ? null : (bool?)decideSubPlot.Invoke(null, [player, sub, use]);
                if (!(decision ?? (bool)canUse.Invoke(null, [player, plot])!)) continue;
                string uid = ((dynamic)player).Guid;
                if (string.IsNullOrWhiteSpace(uid) || uid.Length > 256)
                    throw new InvalidOperationException("Invalid Claims player UID.");
                users.Add(uid);
            }
            return users.Count == 0 ? new(ClaimKind.Unprotected) : new(ClaimKind.Private, users);
        }
    }
}
