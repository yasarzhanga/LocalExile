using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public sealed record GemRequirementSnapshot(int Level, int Strength, int Dexterity, int Intelligence,
        IReadOnlyList<(byte Row, InventoryItem Item)> Equipment, IReadOnlySet<uint> Inactive)
    {
        public bool IgnoreAttributeRequirements { get; init; }

        public IReadOnlyList<(byte Row, uint ItemId, int Socket, Item Gem)> Places => PlacesIn(Equipment);

        public static IReadOnlyList<(byte Row, uint ItemId, int Socket, Item Gem)> PlacesIn(
            IReadOnlyList<(byte Row, InventoryItem Item)> equipment)
        {
            // Snapshot the rows before any item rule runs. Preserve the stable order of equal
            // rows and socket indices, including gaps left by abyss and ineligible gems.
            int n = equipment.Count;
            if (n == 0) return [];
            var ordered = n <= 32 ? equipment.ToArray() : equipment.OrderBy(e => e.Row).ToArray();
            int capacity = 0;
            for (int i = 0; i < ordered.Length; ++i)
            {
                var current = ordered[i];
                capacity += current.Item.Item.Sockets.Count;
                if (n > 32 || i == 0 || ordered[i-1].Row <= current.Row) continue;
                int j = i;
                do { ordered[j] = ordered[j-1]; --j; } while (j > 0 && ordered[j-1].Row > current.Row);
                ordered[j] = current;
            }

            if (capacity == 0) return [];
            var places = new List<(byte Row, uint ItemId, int Socket, Item Gem)>(capacity);
            foreach (var (row, worn) in ordered)
            {
                var host = worn.Item;
                var sockets = host.Sockets;
                if (sockets.Count == 0) continue;
                bool corruptedOnly = RequiresCorruptedSocketedGems(host);
                for (int i = 0; i < sockets.Count; ++i)
                {
                    var socket = sockets[i];
                    if (socket.Colour != SocketColour.Abyss && socket.Gem is { } gem
                        && (!corruptedOnly || gem.Corrupted))
                        places.Add((row, worn.Id, i, gem));
                }
            }
            return places.AsReadOnly();
        }
    }

    // Same supported attribute calculation as pool construction, from a single current equipment read.
    // No PoolsFor/SupportedSkill recursion, pool assignment/refill or old-snapshot cache publication.
    public static GemRequirementSnapshot CurrentGemRequirements(Player player,
        IReadOnlyList<(byte Row, InventoryItem Item)>? equipment = null)
    {
        equipment ??= ItemsOf(player).EquipmentSnapshot();
        var (sources, attributes, inactive, _) = EquipmentStatSources(player, equipment);
        var cls = SkillsFor(player).ClassFor(player.Character.ClassRow);
        int god = player.God ? 1000 : 0;
        var (str, dex, intel) = attributes.Apply(cls.Strength + god, cls.Dexterity + god, cls.Intelligence + god);
        return new(player.Pools.Level, RequirementAttribute(player, Stat.Strength, str),
            RequirementAttribute(player, Stat.Dexterity, dex),
            RequirementAttribute(player, Stat.Intelligence, intel), equipment, inactive)
        {
            IgnoreAttributeRequirements = sources.GetValueOrDefault(Stat.KeystoneSupremeProdigy) != 0
        };
    }

    /// <summary>The character's side of <see cref="GemRequirementsUnmetAt(Player, Item?, GemRequirementSnapshot?, uint?)"/>
    /// (level, attributes, waivers), for the key of a kept answer that depends on which gems are admitted.</summary>
    readonly record struct GemRequirementInputs(int Level, int RequirementLevel, int Strength, int Dexterity, int Intelligence,
        bool IgnoreAttributeRequirements, long ExemptionsRevision)
    {
        public static GemRequirementInputs Of(Player player)
        {
            var pools = player.Pools;
            return new(pools.Level, GameEvents.ResolveRequirementLevel(player, pools.Level),
                RequirementAttribute(player, Stat.Strength, pools.Strength),
                RequirementAttribute(player, Stat.Dexterity, pools.Dexterity),
                RequirementAttribute(player, Stat.Intelligence, pools.Intelligence),
                pools.IgnoreAttributeRequirements, GameEvents.RequirementExemptions.Revision);
        }
    }

    static bool SocketedGemAttributeRequirementsIgnored(ItemCatalog catalog, Item host, SocketColour colour) =>
        ItemModStats.LocalValue(host, catalog.Mods, Stat.LocalGemsSocketedHaveNoAttributeRequirements) != 0
        || colour == SocketColour.Blue && ItemModStats.LocalValue(host, catalog.Mods, Stat.LocalGemsSocketedInBlueSocketsHaveNoAttributeRequirements) != 0;

    internal static (InventoryItem Host, SocketColour Colour)? GemTargetSocket(InventoryItem? host, uint index) =>
        host is not null && index < host.Item.Sockets.Count ? (host, host.Item.Sockets[(int)index].Colour) : null;

    static (InventoryItem Host, SocketColour Colour)? GemRequirementHost(Player player, Item gem,
        GemRequirementSnapshot? snapshot, uint? targetItemId = null)
    {
        var equipment = snapshot?.Equipment ?? ItemsOf(player).EquipmentSnapshot();
        foreach (var (_, host) in equipment)
        {
            if (targetItemId is uint target && target != host.Id) continue;
            foreach (var socket in host.Item.Sockets)
                if (socket.Colour != SocketColour.Abyss && ReferenceEquals(socket.Gem, gem))
                    return (host, socket.Colour);
            // The original public overload knows only the host. Only item-wide exemptions can apply.
            if (targetItemId.HasValue) return (host, SocketColour.White);
        }
        return null;
    }
}
