using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Cjayride.LanternTrinket
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency("shudnal.HipLantern", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("randyknapp.mods.epicloot", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "cjayride.LanternTrinket";
        public const string PluginName = "Lantern Trinket";
        public const string PluginVersion = "1.1.8";

        public static ConfigEntry<bool> EnchantsOnlyWhileLit;
        public static ConfigEntry<string> SeneaLSlot;
        public static ConfigEntry<float> BrightIntensity;
        public static ConfigEntry<float> BrightRange;
        public static ConfigEntry<float> BrightFuel;
        static Harmony _harmony;
        internal static BepInEx.Logging.ManualLogSource Log;
        static MethodInfo _resetCache;
        static MethodInfo _setLight;
        static MethodInfo _setState;
        static readonly object[] _one = new object[1];
        static readonly object[] _two = new object[2];
        static bool _wispPatched;
        internal static bool WispPatched => _wispPatched;
        static bool _haveLight;
        static bool _sawLight;
        static bool _setupFinished;
        static int _setupTicks;
        static float _nextSetup;
        static int _repairRuns;
        static float _nextRepair;
        static Player _repairPlayer;
        internal static bool HideLanternMagic;
        internal static bool InstantLanternEquip;
        internal static bool ForceLightOff;

        private void Awake()
        {
            EnchantsOnlyWhileLit = Config.Bind("General", "EnchantsOnlyWhileLit", true,
                "EpicLoot effects on the hip lantern count only while its light is on.");
            SeneaLSlot = Config.Bind("General", "Lantern cell", "Key",
                new ConfigDescription(
                    "Where the hip lantern sits in SeneaL UI. Key is a dungeon-key cell (wishbone and wisplight stay on Charm). Charm is the wisplight/wishbone cell.",
                    new AcceptableValueList<string>("Key", "Charm", "Belt", "Trinket", "Head", "Cape", "Chest", "Legs")));
            BrightIntensity = Config.Bind("Light", "Bright intensity scale", 1.5f,
                new ConfigDescription("Multiplier on Hip Lantern intensity for the bright setting.",
                    new AcceptableValueRange<float>(1f, 4f)));
            BrightRange = Config.Bind("Light", "Bright range scale", 1.35f,
                new ConfigDescription("Multiplier on Hip Lantern range for the bright setting.",
                    new AcceptableValueRange<float>(1f, 3f)));
            BrightFuel = Config.Bind("Light", "Bright fuel scale", 2f,
                new ConfigDescription("Fuel drain multiplier while the lantern is on bright. Low uses Hip Lantern's normal drain. With Fuel minutes 120, bright lasts about 60 minutes per core.",
                    new AcceptableValueRange<float>(1f, 5f)));
            _harmony = new Harmony(PluginGuid);
            Log = Logger;
            _harmony.PatchAll();
            TryPatchMods();
            Logger.LogInfo("Hip lantern slot comes from the SeneaL slot config. Enchants count only while the light is on.");
        }

        private void LateUpdate()
        {
            if (_setupFinished)
            {
                RepairTick();
                return;
            }

            if (_wispPatched && WispSlot.Ready)
            {
                _setupFinished = true;
                return;
            }

            if (Time.unscaledTime < _nextSetup)
            {
                return;
            }

            _nextSetup = Time.unscaledTime + 0.5f;
            _setupTicks++;
            Mods.Retry();
            TryPatchMods();
            // EnsureWispPatch first: WispSlot.Move needs the IsCharm/SlotFor
            // postfixes, and WispSlot.Apply only runs its equip once per session.
            EnsureWispPatch();
            WispSlot.Apply();
            if (_setupTicks >= 20)
            {
                _setupFinished = true;
            }
        }

        // A corrupted save shows up on login, and a lantern is not always equipped
        // then, so the doll-cell repair also runs on its own for a short window
        // after entering a world. SeneaL's Slots.Ready gates it until the mod's
        // rows exist, and each pass is a single inventory walk.
        void RepairTick()
        {
            Player player = Player.m_localPlayer;
            if (player == null)
            {
                return;
            }

            if (player != _repairPlayer)
            {
                _repairPlayer = player;
                _repairRuns = 0;
                _nextRepair = 0f;
            }

            if (_repairRuns >= 6 || Time.unscaledTime < _nextRepair)
            {
                return;
            }

            _nextRepair = Time.unscaledTime + 2f;
            _repairRuns++;
            WispSlot.RepairNow();
        }

        static void TryPatchMods()
        {
            CountLanternAsCharm.Apply(_harmony);
            LightToggled.Apply(_harmony);
            Brightness.Apply(_harmony);
            QuietEnchantCue.Apply(_harmony);
            HideDarkLanternMagic.Apply(_harmony);
            HipSlot.Apply(_harmony);
        }

        void EnsureWispPatch()
        {
            if (_wispPatched || _harmony == null)
            {
                return;
            }

            CountLanternAsCharm.Apply(_harmony);
            if (!CountLanternAsCharm.Ready)
            {
                return;
            }

            _wispPatched = true;
            Player player = Player.m_localPlayer;
            ItemDrop.ItemData lantern = player == null ? null : Lit.EquippedLantern(player);
            if (lantern != null)
            {
                WispSlot.Move(player, lantern);
            }

            Logger.LogInfo("Hip lantern uses the SeneaL " + (SeneaLSlot != null ? SeneaLSlot.Value : "Charm") + " slot.");
        }

        internal static void OnLightChanged(Player player, ItemDrop.ItemData item, bool on)
        {
            if (player == null || !Lit.IsLantern(item))
            {
                return;
            }

            HideLanternMagic = EnchantsOnlyWhileLit != null && EnchantsOnlyWhileLit.Value && !on;
            if (EnchantsOnlyWhileLit == null || !EnchantsOnlyWhileLit.Value)
            {
                return;
            }

            if (!_haveLight)
            {
                _haveLight = true;
                _sawLight = on;
                return;
            }

            if (on == _sawLight)
            {
                return;
            }

            _sawLight = on;
            HideLanternMagic = !on;
            Lit.ResetMagicTotals(player);
            player.Message(MessageHud.MessageType.TopLeft, on ? Brightness.OnHint(item) : "Lantern off — press " + Keys.Light() + " for light");
        }

        internal static void StartDark(Player player, ItemDrop.ItemData item)
        {
            if (!Lit.IsLantern(item))
            {
                return;
            }

            if (_setLight == null)
            {
                _setLight = Mods.Method("HipLantern.LanternItem", "SetLightEnabled");
            }

            if (_setState == null)
            {
                _setState = Mods.Method("HipLantern.VisEquipmentExtension", "SetLanternState");
            }

            try
            {
                ForceLightOff = true;
                _two[0] = item;
                _two[1] = false;
                _setLight?.Invoke(null, _two);
                VisEquipment vis = player != null ? player.GetComponent<VisEquipment>() : null;
                if (vis != null)
                {
                    _two[0] = vis;
                    _two[1] = item;
                    _setState?.Invoke(null, _two);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                ForceLightOff = false;
            }

            _haveLight = true;
            _sawLight = false;
            HideLanternMagic = EnchantsOnlyWhileLit == null || EnchantsOnlyWhileLit.Value;
            Brightness.Set(item, 0);
            if (player != null)
            {
                player.Message(MessageHud.MessageType.TopLeft, Keys.EquipHint());
            }
        }

        internal static void ResetMagicTotals(Player player)
        {
            if (_resetCache == null)
            {
                Type cache = Mods.Type("EpicLoot.EquipmentEffectCache");
                _resetCache = cache == null ? null : AccessTools.Method(cache, "Reset");
            }

            try
            {
                _one[0] = player;
                _resetCache?.Invoke(null, _one);
            }
            catch (Exception)
            {
            }
        }
    }

    internal static class Mods
    {
        static readonly Dictionary<string, Type> Found = new Dictionary<string, Type>();
        static readonly HashSet<string> Missing = new HashSet<string>();

        public static void Retry()
        {
            Missing.Clear();
        }

        public static Type Type(string fullName)
        {
            if (Found.TryGetValue(fullName, out Type hit))
            {
                return hit;
            }

            if (Missing.Contains(fullName))
            {
                return null;
            }

            Type type = Find(fullName);
            if (type != null)
            {
                Found[fullName] = type;
                return type;
            }

            Missing.Add(fullName);
            return null;
        }

        public static MethodInfo Method(string typeName, string methodName)
        {
            Type type = Type(typeName);
            return type == null ? null : AccessTools.Method(type, methodName);
        }

        static Type Find(string fullName)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Type type = null;
                try
                {
                    type = assemblies[i].GetType(fullName, false);
                }
                catch (Exception)
                {
                }

                if (type != null)
                {
                    return type;
                }
            }

            int dot = fullName.LastIndexOf('.');
            string simple = dot >= 0 ? fullName.Substring(dot + 1) : fullName;
            string ns = dot >= 0 ? fullName.Substring(0, dot) : null;
            for (int i = 0; i < assemblies.Length; i++)
            {
                string name = assemblies[i].GetName().Name;
                if (name == null
                    || (name.IndexOf("HipLantern", StringComparison.OrdinalIgnoreCase) < 0
                        && name.IndexOf("SeneaL", StringComparison.OrdinalIgnoreCase) < 0
                        && name.IndexOf("EpicLoot", StringComparison.OrdinalIgnoreCase) < 0))
                {
                    continue;
                }

                Type[] types;
                try
                {
                    types = assemblies[i].GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types;
                }
                catch (Exception)
                {
                    continue;
                }

                if (types == null)
                {
                    continue;
                }

                for (int t = 0; t < types.Length; t++)
                {
                    Type type = types[t];
                    if (type == null)
                    {
                        continue;
                    }

                    if (type.FullName == fullName || (type.Name == simple && type.Namespace == ns))
                    {
                        return type;
                    }
                }
            }

            return null;
        }
    }

    internal static class WispSlot
    {
        static FieldInfo _useUtility;
        static MethodInfo _apply;
        static MethodInfo _slotCell;
        static bool _layoutReady;
        static MethodInfo _seneaReady;
        static MethodInfo _relocate;
        static MethodInfo _isPlayer;
        static MethodInfo _shown;
        static MethodInfo _evict;
        static MethodInfo _fits;
        static MethodInfo _isEquipCell;
        static MethodInfo _eqRow;
        static MethodInfo _slotFor;
        static MethodInfo _isKeyCell;
        static MethodInfo _freeKey;
        static MethodInfo _pouchChanged;
        static MethodInfo _findMain;
        static PropertyInfo _keysOn;
        static readonly object[] _one = new object[1];
        static readonly object[] _two = new object[2];
        static readonly object[] _three = new object[3];
        static readonly object[] _evictArgs = new object[2];
        static readonly object[] _fitsArgs = new object[4];
        static bool _warnedOff;
        static bool _healReported;

        public static bool Ready => _layoutReady && _slotCell != null;

        public static bool CharmChosen()
        {
            return string.Equals(ChosenName(), "Charm", StringComparison.OrdinalIgnoreCase);
        }

        public static void Apply()
        {
            if (_layoutReady)
            {
                return;
            }

            Lookup();
            if (_useUtility == null)
            {
                return;
            }

            SetConfig(_useUtility, false);
            HipSlot.KeepCustomType();
            HipSlot.RewriteItems();
            _layoutReady = true;
            try
            {
                _apply?.Invoke(null, null);
            }
            catch (Exception)
            {
            }

            Player player = Player.m_localPlayer;
            ItemDrop.ItemData item = WornLantern(player);
            if (player != null && item != null)
            {
                Move(player, item);
                if (!player.IsItemEquiped(item))
                {
                    Plugin.InstantLanternEquip = true;
                    try
                    {
                        player.EquipItem(item, false);
                    }
                    finally
                    {
                        Plugin.InstantLanternEquip = false;
                    }
                }

            }
        }

        public static bool KeyChosen()
        {
            return string.Equals(ChosenName(), "Key", StringComparison.OrdinalIgnoreCase);
        }

        public static bool TrinketChosen()
        {
            return string.Equals(ChosenName(), "Trinket", StringComparison.OrdinalIgnoreCase);
        }

        public static bool BeltChosen()
        {
            return string.Equals(ChosenName(), "Belt", StringComparison.OrdinalIgnoreCase);
        }

        public static void Move(Player player, ItemDrop.ItemData item)
        {
            if (player == null || !Lit.IsLantern(item) || item.m_shared == null)
            {
                return;
            }

            Lookup();
            Inventory inventory = player.GetInventory();
            if (inventory == null)
            {
                return;
            }

            // SeneaL UI draws the equipment doll, the food, action, key, wallet and
            // quiver rows as cells of the player's own inventory grid. The doll row
            // is Slots.EqRow = height - Tail - 5, and its cells are Head 0, Cape 1,
            // Chest 2, Belt 3, Legs 4, Trinket 5, Quiver 6, Charm 7. Writing
            // m_gridPos by hand puts items into those cells, so the game shows a
            // potion in the Head slot and it is saved that way. Anything SeneaL
            // finds in the quiver tail rows is dropped on the ground.
            // Slots.Relocate is the only supported way into a doll cell: it moves
            // the occupant to a legal main-grid cell, keeps worn equipment where
            // it is, and calls Inventory.Changed itself.
            // Slots.Relocate puts an item in Slots.SlotFor(item)'s cell. SeneaL maps
            // a utility item (ItemType 18) to the Belt cell; only this mod's
            // IsCharm/SlotFor postfixes make it say Charm. Move must not run before
            // those patches exist, and not before SeneaL has built its rows.
            if (!Plugin.WispPatched)
            {
                return;
            }

            if (!SeneaReady(inventory) || !SeneaPlayer(inventory))
            {
                return;
            }

            if (KeyChosen())
            {
                PlaceInKey(inventory, item);
                Repair(inventory);
                return;
            }

            if (_relocate == null)
            {
                return;
            }

            int slot = SlotId();
            if (!SlotShown(slot))
            {
                WarnSlotOff(slot);
                return;
            }

            try
            {
                _two[0] = inventory;
                _two[1] = item;
                _relocate.Invoke(null, _two);
            }
            catch (Exception)
            {
            }
            finally
            {
                _two[0] = null;
                _two[1] = null;
            }

            Repair(inventory);
        }

        static void PlaceInKey(Inventory inventory, ItemDrop.ItemData item)
        {
            if (_isKeyCell == null || _freeKey == null)
            {
                return;
            }

            if (InKeyCell(inventory, item))
            {
                return;
            }

            if (!KeysOn())
            {
                WarnSlotOff(-1);
                return;
            }

            object cell;
            try
            {
                _one[0] = inventory;
                cell = _freeKey.Invoke(null, _one);
            }
            catch (Exception)
            {
                return;
            }
            finally
            {
                _one[0] = null;
            }

            if (!(cell is Vector2i pos) || pos.x < 0)
            {
                WarnSlotOff(-1);
                return;
            }

            item.m_gridPos = pos;
            if (_pouchChanged != null)
            {
                try
                {
                    _one[0] = inventory;
                    _pouchChanged.Invoke(null, _one);
                }
                catch (Exception)
                {
                }
                finally
                {
                    _one[0] = null;
                }
            }
        }

        static bool InKeyCell(Inventory inventory, ItemDrop.ItemData item)
        {
            return KeyCell(inventory, item.m_gridPos.x, item.m_gridPos.y);
        }

        public static bool DropWaits(Inventory inventory, int x, int y)
        {
            Lookup();
            if (inventory == null)
            {
                return false;
            }

            if (KeyChosen())
            {
                return KeyCell(inventory, x, y);
            }

            return CallSlot(inventory, x, y);
        }

        static bool KeyCell(Inventory inventory, int x, int y)
        {
            if (_isKeyCell == null)
            {
                return false;
            }

            try
            {
                _three[0] = inventory;
                _three[1] = x;
                _three[2] = y;
                return (bool)_isKeyCell.Invoke(null, _three);
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                _three[0] = null;
            }
        }

        static bool KeysOn()
        {
            if (_keysOn == null)
            {
                return false;
            }

            try
            {
                return (bool)_keysOn.GetValue(null, null);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void RepairNow()
        {
            Player player = Player.m_localPlayer;
            if (player == null || !Plugin.WispPatched)
            {
                return;
            }

            Lookup();
            Inventory inventory = player.GetInventory();
            if (inventory == null || !SeneaReady(inventory) || !SeneaPlayer(inventory))
            {
                return;
            }

            Repair(inventory);
            HipSlot.RewriteItems();
            DropUnequippedLantern(inventory);
        }

        static void DropUnequippedLantern(Inventory inventory)
        {
            if (!KeyChosen())
            {
                return;
            }

            List<ItemDrop.ItemData> items = inventory.m_inventory;
            if (items == null)
            {
                return;
            }

            for (int i = 0; i < items.Count; i++)
            {
                ItemDrop.ItemData item = items[i];
                if (item != null && !item.m_equipped && Lit.IsLantern(item) && InKeyCell(inventory, item))
                {
                    ToMain(inventory, item);
                }
            }
        }

        public static void OnUnequip(Player player, ItemDrop.ItemData item)
        {
            if (player == null || !Lit.IsLantern(item))
            {
                return;
            }

            Lookup();
            Inventory inventory = player.GetInventory();
            if (inventory == null)
            {
                return;
            }

            // Key cells are not equipment doll cells. SeneaL Evict only moves
            // doll cells, so an unequipped lantern would sit in the key row
            // like a dungeon key until the player dragged it out.
            if (KeyChosen() && InKeyCell(inventory, item))
            {
                ToMain(inventory, item);
                return;
            }

            Evict(inventory, item);
        }

        public static void ParkInBag(Inventory inventory, ItemDrop.ItemData item)
        {
            ToMain(inventory, item);
        }

        static void ToMain(Inventory inventory, ItemDrop.ItemData item)
        {
            if (_findMain == null)
            {
                return;
            }

            object cell;
            try
            {
                _two[0] = inventory;
                _two[1] = true;
                cell = _findMain.Invoke(null, _two);
            }
            catch (Exception)
            {
                return;
            }
            finally
            {
                _two[0] = null;
            }

            if (!(cell is Vector2i pos) || pos.x < 0)
            {
                return;
            }

            item.m_gridPos = pos;
            if (_pouchChanged != null)
            {
                try
                {
                    _one[0] = inventory;
                    _pouchChanged.Invoke(null, _one);
                }
                catch (Exception)
                {
                }
                finally
                {
                    _one[0] = null;
                }
            }
        }

        // 1.1.2 and earlier wrote m_gridPos straight into SeneaL's reserved rows, so
        // a save can already hold a potion in the Head cell, a backpack in the Charm
        // cell, or two items stacked on one doll cell. SeneaL's own rule for those
        // cells is Slots.Fits; an item that does not fit belongs in the main grid.
        // Slots.Evict is SeneaL's supported way to move such an item there, and it
        // never unequips anything, so ammo stays worn.
        static void Repair(Inventory inventory)
        {
            if (_evict == null || _fits == null || _isEquipCell == null || _slotFor == null)
            {
                return;
            }

            List<ItemDrop.ItemData> items = inventory.m_inventory;
            if (items == null)
            {
                return;
            }

            Player player = Player.m_localPlayer;
            int width = inventory.m_width;
            int eqRow = EqRow(inventory);
            int healed = 0;
            for (int i = 0; i < items.Count; i++)
            {
                ItemDrop.ItemData item = items[i];
                if (item == null || item.m_shared == null)
                {
                    continue;
                }

                // The lantern is this mod's item; Move decides where it sits.
                // Repair must never evict it, not even when SeneaL's Fits() calls
                // the cell illegal (the Belt slot is one such case).
                if (Lit.IsLantern(item))
                {
                    continue;
                }

                int x = item.m_gridPos.x;
                int y = item.m_gridPos.y;
                if (x < 0 || y < 0 || x >= width)
                {
                    continue;
                }

                // Only the equipment doll cells are repaired. The food, action, key
                // and wallet rows and the quiver rows belong to SeneaL and to the
                // mods that own them, and moving their contents is not ours to do.
                if (y != eqRow)
                {
                    continue;
                }

                if (!CallSlot(inventory, x, y))
                {
                    continue;
                }

                if (Fits(inventory, x, y, item))
                {
                    continue;
                }

                if (item.m_equipped)
                {
                    // Two items on one doll cell: 1.1.2 stacked them there. The
                    // lantern keeps the cell (it is skipped above), everything else
                    // goes to the main grid. SeneaL's Evict leaves m_equipped alone,
                    // so worn ammo stays worn.
                    if (CountAt(inventory, x, y) > 1)
                    {
                        Evict(inventory, item);
                        if (item.m_gridPos.x != x || item.m_gridPos.y != y)
                        {
                            healed++;
                        }
                    }

                    // Gear with a slot of its own (backpack, quiver, rings, neck,
                    // finger) belongs in that cell, worn. Relocate is SeneaL's own
                    // move: it swaps a free cell's occupant and does nothing for an
                    // item SeneaL has no slot for (potions, for example).
                    Relocate(inventory, item);
                    if (item.m_gridPos.x != x || item.m_gridPos.y != y)
                    {
                        if (!Fits(inventory, item.m_gridPos.x, item.m_gridPos.y, item))
                        {
                            continue;
                        }

                        healed++;
                        continue;
                    }

                    // Anything SeneaL gives a doll slot to (cape, backpack, quiver,
                    // rings, neck, finger, armour, utility) stays worn: if Relocate
                    // could not place it, its owner mod (for example SeneaL Cape On
                    // Login) is responsible for it, not this repair. Only slotless
                    // items — potions, food, tools — are taken off and evicted.
                    // That is the 1.1.2 corruption signature: a potion in the head.
                    if (IsAmmo(item) || SlotFor(item) >= 0)
                    {
                        continue;
                    }

                    if (player != null)
                    {
                        player.UnequipItem(item, false);
                    }

                    // SeneaL's UnequipItem postfix evicts the item into the grid.
                    // It is skipped when Suspend is on, so evict here as well.
                    Evict(inventory, item);
                    if (item.m_gridPos.x != x || item.m_gridPos.y != y)
                    {
                        healed++;
                    }

                    continue;
                }

                Evict(inventory, item);
                if (item.m_gridPos.x != x || item.m_gridPos.y != y)
                {
                    healed++;
                }
            }

            if (healed > 0 && !_healReported)
            {
                _healReported = true;
                Plugin.Log.LogWarning("Moved " + healed + " item(s) out of the SeneaL equipment doll cells. These "
                    + "were placed there by Lantern Trinket 1.1.2, which wrote grid positions directly. Gear with a "
                    + "slot of its own (backpack, quiver) is back in that slot; anything else is in the inventory "
                    + "and can be equipped again.");
            }
        }

        // SeneaL's own answer to "does this item own a doll cell?". A cape (Shoulder)
        // is 1, a backpack 8, a quiver 6, rings 9/10. -1 means slotless: a potion,
        // food, a tool. Unbound means unknown, so answer as if it has a slot and
        // leave the item alone.
        static int SlotFor(ItemDrop.ItemData item)
        {
            if (_slotFor == null)
            {
                return int.MaxValue;
            }

            try
            {
                _one[0] = item;
                return (int)_slotFor.Invoke(null, _one);
            }
            catch (Exception)
            {
                return int.MaxValue;
            }
        }

        static int EqRow(Inventory inventory)
        {
            if (_eqRow == null)
            {
                return int.MinValue;
            }

            try
            {
                _one[0] = inventory;
                return (int)_eqRow.Invoke(null, _one);
            }
            catch (Exception)
            {
                return int.MinValue;
            }
        }

        static int CountAt(Inventory inventory, int x, int y)
        {
            List<ItemDrop.ItemData> items = inventory.m_inventory;
            if (items == null)
            {
                return 0;
            }

            int count = 0;
            for (int i = 0; i < items.Count; i++)
            {
                ItemDrop.ItemData item = items[i];
                if (item != null && item.m_gridPos.x == x && item.m_gridPos.y == y)
                {
                    count++;
                }
            }

            return count;
        }

        static void Relocate(Inventory inventory, ItemDrop.ItemData item)
        {
            if (_relocate == null)
            {
                return;
            }

            try
            {
                _two[0] = inventory;
                _two[1] = item;
                _relocate.Invoke(null, _two);
            }
            catch (Exception)
            {
            }
            finally
            {
                _two[0] = null;
                _two[1] = null;
            }
        }

        static bool IsAmmo(ItemDrop.ItemData item)
        {
            ItemDrop.ItemData.ItemType type = item.m_shared.m_itemType;
            return type == ItemDrop.ItemData.ItemType.Ammo || type == ItemDrop.ItemData.ItemType.AmmoNonEquipable;
        }

        static void Evict(Inventory inventory, ItemDrop.ItemData item)
        {
            try
            {
                _evictArgs[0] = inventory;
                _evictArgs[1] = item;
                _evict.Invoke(null, _evictArgs);
            }
            catch (Exception)
            {
            }
            finally
            {
                _evictArgs[0] = null;
                _evictArgs[1] = null;
            }
        }

        static bool CallSlot(Inventory inventory, int x, int y)
        {
            try
            {
                _three[0] = inventory;
                _three[1] = x;
                _three[2] = y;
                return (bool)_isEquipCell.Invoke(null, _three);
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                _three[0] = null;
            }
        }

        static bool Fits(Inventory inventory, int x, int y, ItemDrop.ItemData item)
        {
            if (_fits == null)
            {
                return true;
            }

            try
            {
                _fitsArgs[0] = inventory;
                _fitsArgs[1] = item;
                _fitsArgs[2] = x;
                _fitsArgs[3] = y;
                return (bool)_fits.Invoke(null, _fitsArgs);
            }
            catch (Exception)
            {
                return true;
            }
            finally
            {
                _fitsArgs[0] = null;
                _fitsArgs[1] = null;
            }
        }

        static bool SlotShown(int slot)
        {
            if (_shown == null)
            {
                return true;
            }

            try
            {
                return (bool)_shown.Invoke(null, new object[] { slot });
            }
            catch (Exception)
            {
                return true;
            }
        }

        static void WarnSlotOff(int slot)
        {
            if (_warnedOff)
            {
                return;
            }

            _warnedOff = true;
            Plugin.Log.LogWarning("The SeneaL " + ChosenName() + " slot is not available (KeySlotCount 0, or both key cells full), "
                + "so the hip lantern stays in the normal inventory rows.");
        }

        static bool SeneaReady(Inventory inventory)
        {
            if (_seneaReady == null)
            {
                return false;
            }

            try
            {
                _one[0] = inventory;
                return (bool)_seneaReady.Invoke(null, _one);
            }
            catch (Exception)
            {
                return false;
            }
        }

        static bool SeneaPlayer(Inventory inventory)
        {
            if (_isPlayer == null)
            {
                return false;
            }

            try
            {
                _one[0] = inventory;
                return (bool)_isPlayer.Invoke(null, _one);
            }
            catch (Exception)
            {
                return false;
            }
        }

        static string ChosenName()
        {
            string name = Plugin.SeneaLSlot != null ? Plugin.SeneaLSlot.Value : "Key";
            return string.IsNullOrEmpty(name) ? "Key" : name;
        }

        public static int SlotId()
        {
            switch (ChosenName().ToLowerInvariant())
            {
                case "belt": return 3;
                case "trinket": return 5;
                case "head": return 0;
                case "cape": return 1;
                case "chest": return 2;
                case "legs": return 4;
                default: return 7;
            }
        }

        static ItemDrop.ItemData WornLantern(Player player)
        {
            if (player == null)
            {
                return null;
            }

            ItemDrop.ItemData equipped = Lit.EquippedLantern(player);
            if (equipped != null)
            {
                return equipped;
            }

            Inventory inventory = player.GetInventory();
            List<ItemDrop.ItemData> items = inventory == null ? null : inventory.m_inventory;
            if (items == null)
            {
                return null;
            }

            ItemDrop.ItemData any = null;
            for (int i = 0; i < items.Count; i++)
            {
                if (!Lit.IsLantern(items[i]))
                {
                    continue;
                }

                any = items[i];
                if (items[i].m_equipped)
                {
                    return items[i];
                }
            }

            return any;
        }

        static void SetConfig(FieldInfo field, object next)
        {
            if (field == null)
            {
                return;
            }

            object entry = field.GetValue(null);
            PropertyInfo value = entry == null ? null : entry.GetType().GetProperty("Value");
            if (value == null || Equals(value.GetValue(entry, null), next))
            {
                return;
            }

            value.SetValue(entry, next, null);
        }

        static void Lookup()
        {
            Type slots = Mods.Type("SeneaLUI.Inv.Slots");
            if (_slotCell == null && slots != null)
            {
                _slotCell = AccessTools.Method(slots, "SlotCell");
                _seneaReady = AccessTools.Method(slots, "Ready");
                _relocate = AccessTools.Method(slots, "Relocate");
                _isPlayer = AccessTools.Method(slots, "IsPlayer");
                _shown = AccessTools.Method(slots, "Shown");
                _evict = AccessTools.Method(slots, "Evict");
                _fits = AccessTools.Method(slots, "Fits");
                _isEquipCell = AccessTools.Method(slots, "IsEquipCell");
                _eqRow = AccessTools.Method(slots, "EqRow");
                _slotFor = AccessTools.Method(slots, "SlotFor");
                _isKeyCell = AccessTools.Method(slots, "IsKeyCell");
                _keysOn = AccessTools.Property(slots, "KeysOn");
                _findMain = AccessTools.Method(slots, "FindMain");
            }

            if (_freeKey == null)
            {
                Type pouch = Mods.Type("SeneaLUI.Inv.Pouch");
                if (pouch != null)
                {
                    _freeKey = AccessTools.Method(pouch, "FreeKey", new[] { typeof(Inventory) });
                    _pouchChanged = AccessTools.Method(pouch, "Changed", new[] { typeof(Inventory) });
                }
            }

            if (_useUtility != null && _apply != null && _slotCell != null)
            {
                return;
            }

            Type plugin = Mods.Type("HipLantern.HipLantern");
            Type lantern = Mods.Type("HipLantern.LanternItem");
            if (_useUtility == null && plugin != null)
            {
                _useUtility = AccessTools.Field(plugin, "itemSlotUtility");
                HipSlot.Bind(plugin);
            }

            if (_apply == null && lantern != null)
            {
                _apply = AccessTools.Method(lantern, "PatchLanternItemOnConfigChange");
            }
        }
    }

    // Hip Lantern's pack config still had Slot type = 24 (vanilla Trinket). EquipItem
    // then unequips m_trinketItem (the necklace). Custom type 56 is Hip Lantern's
    // own hip attach and does not share the necklace cell. H only finds a lantern
    // whose type matches GetItemType, so a type-24 lantern also fails the toggle
    // after the necklace steal, or after the necklace is put back on.
    internal static class HipSlot
    {
        public const int CustomType = 56;
        static FieldInfo _slotType;
        static MethodInfo _patchItems;
        static bool _typePatched;
        static bool _inventoryPatched;

        public static void Bind(Type plugin)
        {
            if (_slotType == null && plugin != null)
            {
                _slotType = AccessTools.Field(plugin, "itemSlotType");
            }
        }

        public static void Apply(Harmony harmony)
        {
            if (_typePatched || harmony == null)
            {
                return;
            }

            MethodInfo getType = Mods.Method("HipLantern.LanternItem", "GetItemType");
            if (getType == null)
            {
                return;
            }

            // Prefix skip: Hip Lantern's H toggle and IsLanternItem both require
            // item type == GetItemType(). A postfix leaving config at 24 still
            // lets EquipItem steal the necklace if Coerce has not run yet.
            try
            {
                harmony.Patch(getType, prefix: new HarmonyMethod(typeof(HipSlot), nameof(UseCustomType)));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("Could not patch HipLantern.GetItemType: " + ex.Message);
                return;
            }

            _typePatched = true;
            KeepCustomType();
            RewriteItems();
            Plugin.Log.LogInfo("Hip lantern item type is custom 56, not vanilla Trinket. Necklace stays equipped.");
        }

        public static void KeepCustomType()
        {
            if (WispSlot.TrinketChosen())
            {
                return;
            }

            Bind(Mods.Type("HipLantern.HipLantern"));
            if (_slotType == null)
            {
                return;
            }

            object entry = _slotType.GetValue(null);
            PropertyInfo value = entry == null ? null : entry.GetType().GetProperty("Value");
            if (value == null)
            {
                return;
            }

            object now = value.GetValue(entry, null);
            int n = now is int i ? i : 0;
            if (n == CustomType)
            {
                return;
            }

            if (n == (int)ItemDrop.ItemData.ItemType.Trinket
                || n == (int)ItemDrop.ItemData.ItemType.Utility
                || n == (int)ItemDrop.ItemData.ItemType.Helmet
                || n == (int)ItemDrop.ItemData.ItemType.Chest
                || n == (int)ItemDrop.ItemData.ItemType.Legs
                || n == (int)ItemDrop.ItemData.ItemType.Shoulder)
            {
                value.SetValue(entry, CustomType, null);
            }
        }

        public static void RewriteItems()
        {
            if (WispSlot.TrinketChosen())
            {
                return;
            }

            Player player = Player.m_localPlayer;
            Inventory inventory = player == null ? null : player.GetInventory();
            List<ItemDrop.ItemData> items = inventory == null ? null : inventory.m_inventory;
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    Coerce(items[i]);
                }
            }

            PatchInventoryOnce();
            ReleaseNecklace(player);
        }

        internal static void PatchInventoryOnce()
        {
            if (_inventoryPatched)
            {
                return;
            }

            if (_patchItems == null)
            {
                _patchItems = Mods.Method("HipLantern.LanternItem", "PatchLanternItemOnConfigChange");
            }

            try
            {
                _patchItems?.Invoke(null, null);
                _inventoryPatched = true;
            }
            catch (Exception)
            {
            }
        }

        public static void ReleaseNecklace(Player player)
        {
            if (player == null || WispSlot.TrinketChosen())
            {
                return;
            }

            ItemDrop.ItemData worn = player.m_trinketItem;
            if (worn == null || !Lit.IsLantern(worn))
            {
                return;
            }

            Coerce(worn);
            player.m_trinketItem = null;
            if (!player.IsItemEquiped(worn))
            {
                Plugin.InstantLanternEquip = true;
                try
                {
                    player.EquipItem(worn, false);
                }
                finally
                {
                    Plugin.InstantLanternEquip = false;
                }
            }
            else
            {
                player.SetupEquipment();
            }
        }

        static bool UseCustomType(ref ItemDrop.ItemData.ItemType __result)
        {
            if (WispSlot.TrinketChosen())
            {
                return true;
            }

            __result = (ItemDrop.ItemData.ItemType)CustomType;
            return false;
        }

        public static void Coerce(ItemDrop.ItemData item)
        {
            if (!_typePatched || item?.m_shared == null || !Lit.IsLantern(item) || WispSlot.TrinketChosen())
            {
                return;
            }

            if (item.m_shared.m_itemType != (ItemDrop.ItemData.ItemType)CustomType)
            {
                item.m_shared.m_itemType = (ItemDrop.ItemData.ItemType)CustomType;
            }
        }
    }

    // Refuel/repair crafting removes the upgrade item and spawns a fresh HipLantern stack entry.
    // Hip Lantern only merges customData on brand-new crafts, so EpicLoot enchants were lost
    // (and the hip reference cleared) after refuel.
    [HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
    internal static class LanternCraftKeep
    {
        static Dictionary<string, string> _savedCustom;
        static Vector2i _savedPos;
        static int _savedVariant;
        static bool _wasWorn;

        [HarmonyPriority(Priority.First)]
        static void Prefix(InventoryGui __instance)
        {
            _savedCustom = null;
            ItemDrop.ItemData upgrade = __instance == null ? null : __instance.m_craftUpgradeItem;
            Recipe recipe = __instance == null ? null : __instance.m_craftRecipe;
            if (upgrade == null || recipe == null || !Lit.IsLantern(upgrade) || !Lit.IsLanternRecipe(recipe))
            {
                return;
            }

            Player player = Player.m_localPlayer;
            _savedPos = upgrade.m_gridPos;
            _savedVariant = upgrade.m_variant;
            _savedCustom = Lit.CopyCustom(upgrade);
            _wasWorn = player != null && Lit.EquippedLantern(player) == upgrade;
        }

        [HarmonyPriority(Priority.Last)]
        static void Postfix()
        {
            if (_savedCustom == null || _savedCustom.Count == 0)
            {
                return;
            }

            Player player = Player.m_localPlayer;
            Inventory inventory = player == null ? null : player.GetInventory();
            ItemDrop.ItemData item = Lit.FindLanternAt(inventory, _savedPos, _savedVariant);
            if (item == null)
            {
                Plugin.Log.LogWarning("Hip lantern craft finished but no lantern was found at the expected cell; check the ground nearby.");
                _savedCustom = null;
                return;
            }

            Lit.MergeCustom(item, _savedCustom);
            if (_wasWorn && player != null)
            {
                Plugin.InstantLanternEquip = true;
                try
                {
                    WispSlot.Move(player, item);
                    player.EquipItem(item, false);
                }
                finally
                {
                    Plugin.InstantLanternEquip = false;
                }
            }

            _savedCustom = null;
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
    internal static class EquipIntoWisp
    {
        [HarmonyPrefix]
        [HarmonyPriority(950)]
        static bool Prefix(Humanoid __instance, ItemDrop.ItemData item)
        {
            HipSlot.Coerce(item);
            return WearWait.AllowEquip(__instance, item);
        }

        // Hip Lantern's EquipItem postfix sets __result after vanilla fails on
        // custom type 56. Run last so Move/StartDark see that success; otherwise
        // H never binds because the hip lantern was never SetHipLantern.
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        static void Postfix(Humanoid __instance, ItemDrop.ItemData item, bool __result)
        {
            if (!__result || !(__instance is Player player))
            {
                return;
            }

            WispSlot.Move(player, item);
            Plugin.StartDark(player, item);
        }
    }

    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.OnSelectedItem))]
    internal static class LanternDragWait
    {
        [HarmonyPrefix]
        [HarmonyPriority(1000)]
        static bool Prefix(InventoryGui __instance, InventoryGrid grid, Vector2i pos)
        {
            return WearWait.AllowDrag(__instance, grid, pos);
        }
    }

    [HarmonyPatch(typeof(InventoryGrid), nameof(InventoryGrid.DropItem))]
    internal static class LanternGridDrop
    {
        [HarmonyPrefix]
        [HarmonyPriority(1000)]
        static bool Prefix(InventoryGrid __instance, ItemDrop.ItemData item, Vector2i pos)
        {
            return WearWait.AllowDrop(__instance, item, pos);
        }
    }

    [HarmonyPatch(typeof(Player), "UpdateActionQueue")]
    internal static class LanternQueueTick
    {
        static void Prefix()
        {
            WearWait.QueueStart();
        }

        static void Postfix()
        {
            WearWait.QueueEnd();
        }
    }

    // SeneaL key cells are a pouch, so a drag-drop skips the wear timer.
    // Harmony PatchAll only applies types marked [HarmonyPatch]; the wait
    // helpers live here and the patch types above call them.
    internal static class WearWait
    {
        static MethodInfo _queueEquip;
        static bool _queueTick;
        static readonly object[] _one = new object[1];

        public static void QueueStart()
        {
            _queueTick = true;
        }

        public static void QueueEnd()
        {
            _queueTick = false;
        }

        public static bool AllowDrag(InventoryGui gui, InventoryGrid grid, Vector2i pos)
        {
            if (gui == null || gui.m_dragGo == null)
            {
                return true;
            }

            return AllowOnto(gui, grid, gui.m_dragItem, pos);
        }

        public static bool AllowDrop(InventoryGrid grid, ItemDrop.ItemData item, Vector2i pos)
        {
            return AllowOnto(InventoryGui.instance, grid, item, pos);
        }

        public static bool AllowEquip(Humanoid humanoid, ItemDrop.ItemData item)
        {
            if (Plugin.InstantLanternEquip || _queueTick)
            {
                return true;
            }

            if (!(humanoid is Player player) || player != Player.m_localPlayer)
            {
                return true;
            }

            if (!ShouldWait(item) || player.IsItemEquiped(item))
            {
                return true;
            }

            if (!InventoryGui.IsVisible())
            {
                return true;
            }

            QueueWear(player, item);
            return false;
        }

        static bool AllowOnto(InventoryGui gui, InventoryGrid grid, ItemDrop.ItemData item, Vector2i pos)
        {
            if (!ShouldWait(item))
            {
                return true;
            }

            Player player = Player.m_localPlayer;
            Inventory inventory = player == null ? null : player.GetInventory();
            if (player == null || grid == null || inventory == null || grid.GetInventory() != inventory)
            {
                return true;
            }

            if (!WispSlot.DropWaits(inventory, pos.x, pos.y))
            {
                return true;
            }

            QueueWear(player, item);
            gui?.SetupDragItem(null, null, 1);
            return false;
        }

        static bool ShouldWait(ItemDrop.ItemData item)
        {
            return item?.m_shared != null
                && Lit.IsLantern(item)
                && !item.m_equipped
                && item.m_shared.m_equipDuration > 0f;
        }

        static void QueueWear(Player player, ItemDrop.ItemData item)
        {
            if (_queueEquip == null)
            {
                _queueEquip = AccessTools.Method(typeof(Player), "QueueEquipAction");
            }

            try
            {
                _one[0] = item;
                _queueEquip?.Invoke(player, _one);
            }
            catch (Exception)
            {
            }
            finally
            {
                _one[0] = null;
            }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.UnequipItem))]
    internal static class UnequipLantern
    {
        [HarmonyPriority(Priority.Last)]
        static void Postfix(Humanoid __instance, ItemDrop.ItemData item)
        {
            if (!(__instance is Player player) || !Lit.IsLantern(item))
            {
                return;
            }

            Plugin.HideLanternMagic = false;
            if (!Plugin.InstantLanternEquip)
            {
                WispSlot.OnUnequip(player, item);
            }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.DropItem))]
    internal static class KeepLanternInBag
    {
        static bool Prefix(Inventory inventory, ItemDrop.ItemData item)
        {
            if (!Lit.IsLantern(item) || inventory == null)
            {
                return true;
            }

            if (!WispSlot.DropWaits(inventory, item.m_gridPos.x, item.m_gridPos.y))
            {
                return true;
            }

            WispSlot.ParkInBag(inventory, item);
            Plugin.Log.LogWarning("Stopped SeneaL from dumping the hip lantern on the ground. It stays in your inventory.");
            return false;
        }
    }

    internal static class Brightness
    {
        const string Key = "LanternTrinketBrightness";
        static bool _applied;
        static FieldInfo _mainLight;
        static FieldInfo _spotLight;
        static FieldInfo _flicker;
        static FieldInfo _lod;
        static FieldInfo _character;

        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null)
            {
                return;
            }

            MethodInfo setLight = Mods.Method("HipLantern.LanternItem", "SetLightEnabled");
            MethodInfo update = Mods.Method("HipLantern.LanternLightController", "Update");
            MethodInfo publish = Mods.Method("HipLantern.LanternLightController", "PublishSwitchEffect");
            if (setLight == null)
            {
                return;
            }

            harmony.Patch(setLight, prefix: new HarmonyMethod(typeof(Brightness), nameof(BeforeSet)));
            if (update != null)
            {
                harmony.Patch(update, postfix: new HarmonyMethod(typeof(Brightness), nameof(AfterVisual)));
            }

            if (publish != null)
            {
                harmony.Patch(publish, prefix: new HarmonyMethod(typeof(Brightness), nameof(BeforeCue)));
            }

            MethodInfo drain = AccessTools.Method(typeof(Humanoid), "DrainEquipedItemDurability");
            if (drain != null)
            {
                harmony.Patch(drain, prefix: new HarmonyMethod(typeof(Brightness), nameof(BeforeDrain))
                {
                    priority = Priority.Last
                });
            }

            _applied = true;
        }

        static void BeforeDrain(ItemDrop.ItemData item, ref float dt)
        {
            if (dt <= 0f || !Lit.IsLantern(item) || Get(item) < 2)
            {
                return;
            }

            dt *= Plugin.BrightFuel != null ? Plugin.BrightFuel.Value : 2f;
        }

        public static int Get(ItemDrop.ItemData item)
        {
            if (item?.m_customData != null && item.m_customData.TryGetValue(Key, out string raw)
                && int.TryParse(raw, out int level))
            {
                return level;
            }

            return Lit.LightOn(item) ? 1 : 0;
        }

        public static void Set(ItemDrop.ItemData item, int level)
        {
            if (item?.m_customData == null)
            {
                return;
            }

            if (level <= 0)
            {
                item.m_customData.Remove(Key);
                return;
            }

            item.m_customData[Key] = level.ToString();
        }

        public static string OnHint(ItemDrop.ItemData item)
        {
            return Get(item) >= 2 ? "Lantern bright (EpicLoot active)" : "Lantern low (EpicLoot active)";
        }

        static bool BeforeSet(ItemDrop.ItemData item, ref bool enabled, ref bool __result)
        {
            if (!Lit.IsLantern(item))
            {
                return true;
            }

            if (Plugin.ForceLightOff)
            {
                Set(item, 0);
                return true;
            }

            if (enabled)
            {
                if (Get(item) != 2)
                {
                    Set(item, 1);
                }

                return true;
            }

            if (Lit.LightOn(item) && Get(item) != 2)
            {
                Set(item, 2);
                __result = true;
                Player player = Player.m_localPlayer;
                if (player != null)
                {
                    player.Message(MessageHud.MessageType.TopLeft, "Lantern bright (EpicLoot active)");
                }

                return false;
            }

            Set(item, 0);
            return true;
        }

        static void BeforeCue(Player player, ref int variant)
        {
            if (variant != 1)
            {
                return;
            }

            ItemDrop.ItemData item = Lit.EquippedLantern(player);
            if (Get(item) >= 2)
            {
                variant = 0;
            }
        }

        static void AfterVisual(MonoBehaviour __instance)
        {
            Bind(__instance.GetType());
            Character character = _character == null ? null : _character.GetValue(__instance) as Character;
            Player player = character as Player;
            if (player == null)
            {
                return;
            }

            ItemDrop.ItemData item = Lit.EquippedLantern(player);
            if (Get(item) < 2)
            {
                return;
            }

            float intensity = Plugin.BrightIntensity != null ? Plugin.BrightIntensity.Value : 1.5f;
            float range = Plugin.BrightRange != null ? Plugin.BrightRange.Value : 1.35f;
            ScaleLight(_mainLight == null ? null : _mainLight.GetValue(__instance) as Light, intensity, range);
            ScaleLight(_spotLight == null ? null : _spotLight.GetValue(__instance) as Light, intensity, range);
            object flicker = _flicker == null ? null : _flicker.GetValue(__instance);
            if (flicker is LightFlicker lightFlicker)
            {
                lightFlicker.m_baseIntensity *= intensity;
            }

            object lod = _lod == null ? null : _lod.GetValue(__instance);
            if (lod is LightLod lightLod)
            {
                lightLod.m_baseRange *= range;
                lightLod.m_lightDistance *= range;
            }
        }

        static void ScaleLight(Light light, float intensity, float range)
        {
            if (light == null)
            {
                return;
            }

            light.intensity *= intensity;
            light.range *= range;
        }

        static void Bind(Type type)
        {
            if (_mainLight != null || type == null)
            {
                return;
            }

            _mainLight = AccessTools.Field(type, "m_mainLight");
            _spotLight = AccessTools.Field(type, "m_spotLight");
            _flicker = AccessTools.Field(type, "m_mainLightFlicker");
            _lod = AccessTools.Field(type, "m_mainLightLod");
            _character = AccessTools.Field(type, "m_character");
        }
    }

    internal static class LightToggled
    {
        static bool _applied;

        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null)
            {
                return;
            }

            MethodInfo method = Mods.Method("HipLantern.LanternItem", "SetLightEnabled");
            if (method == null)
            {
                return;
            }

            harmony.Patch(method, postfix: new HarmonyMethod(typeof(LightToggled), nameof(Postfix)));
            _applied = true;
        }

        static void Postfix(ItemDrop.ItemData item)
        {
            Player player = Player.m_localPlayer;
            if (player == null || item == null)
            {
                return;
            }

            Plugin.OnLightChanged(player, item, Lit.LightOn(item));
        }
    }

    internal static class CountLanternAsCharm
    {
        static bool _ready;

        public static bool Ready => _ready;

        public static void Apply(Harmony harmony)
        {
            if (_ready || harmony == null)
            {
                return;
            }

            MethodInfo isCharm = Mods.Method("SeneaLUI.Inv.Slots", "IsCharm");
            MethodInfo slotFor = Mods.Method("SeneaLUI.Inv.Slots", "SlotFor");
            MethodInfo isKey = Mods.Method("SeneaLUI.Inv.Slots", "IsKey");
            MethodInfo fits = Mods.Method("SeneaLUI.Inv.Slots", "Fits");
            if (isCharm == null || slotFor == null || isKey == null || fits == null)
            {
                return;
            }

            harmony.Patch(isCharm, postfix: new HarmonyMethod(typeof(CountLanternAsCharm), nameof(Postfix)));
            harmony.Patch(slotFor, postfix: new HarmonyMethod(typeof(CountLanternAsCharm), nameof(Slot)));
            harmony.Patch(isKey, postfix: new HarmonyMethod(typeof(CountLanternAsCharm), nameof(AsKey)));
            harmony.Patch(fits, postfix: new HarmonyMethod(typeof(CountLanternAsCharm), nameof(Fits)));
            _ready = true;
        }

        public static void Fits(Inventory inv, ItemDrop.ItemData item, int x, int y, ref bool __result)
        {
            if (__result || !Lit.IsLantern(item) || inv == null)
            {
                return;
            }

            if (WispSlot.KeyChosen() && WispSlot.DropWaits(inv, x, y))
            {
                __result = true;
            }
        }

        public static void Postfix(ItemDrop.ItemData item, ref bool __result)
        {
            if (WispSlot.CharmChosen() && Lit.IsLantern(item))
            {
                __result = true;
            }
        }

        public static void AsKey(ItemDrop.ItemData item, ref bool __result)
        {
            if (WispSlot.KeyChosen() && Lit.IsLantern(item))
            {
                __result = true;
            }
        }

        public static void Slot(ItemDrop.ItemData item, ref int __result)
        {
            if (!Lit.IsLantern(item))
            {
                return;
            }

            if (WispSlot.KeyChosen())
            {
                __result = -1;
                return;
            }

            __result = WispSlot.SlotId();
        }
    }

    internal static class QuietEnchantCue
    {
        static readonly string[] CuePrefabs =
        {
            "sfx_Potion_eitr_Start",
            "sfx_Potion_stamina_Start",
            "sfx_gui_craft"
        };

        static GameObject _cuePrefab;
        static bool _applied;

        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null)
            {
                return;
            }

            MethodInfo method = Mods.Method("HipLantern.LanternLightController", "EmitSwitchEffect");
            if (method == null)
            {
                return;
            }

            harmony.Patch(method, prefix: new HarmonyMethod(typeof(QuietEnchantCue), nameof(Prefix)));
            _applied = true;
        }

        static bool Prefix(Component __instance, int variant)
        {
            if (variant != 0 && variant != 2)
            {
                return true;
            }

            Play(__instance.transform.position);
            return false;
        }

        static void Play(Vector3 position)
        {
            if (_cuePrefab == null)
            {
                if (ZNetScene.instance == null)
                {
                    return;
                }

                for (int i = 0; i < CuePrefabs.Length; i++)
                {
                    _cuePrefab = ZNetScene.instance.GetPrefab(CuePrefabs[i]);
                    if (_cuePrefab != null)
                    {
                        break;
                    }
                }
            }

            if (_cuePrefab == null)
            {
                return;
            }

            GameObject cue = UnityEngine.Object.Instantiate(_cuePrefab, position, Quaternion.identity);
            ZSFX sfx = cue.GetComponentInChildren<ZSFX>();
            if (sfx != null)
            {
                sfx.SetVolumeModifier(0.35f);
            }
        }
    }

    internal static class Lit
    {
        static MethodInfo _isLantern;
        static MethodInfo _lightOn;
        static MethodInfo _equipped;
        static readonly object[] _one = new object[1];
        static bool _lookedUp;

        public static bool IsLanternRecipe(Recipe recipe)
        {
            if (recipe?.m_item == null)
            {
                return false;
            }

            if (recipe.m_item.name == "HipLantern")
            {
                return true;
            }

            return IsLantern(recipe.m_item.m_itemData);
        }

        public static Dictionary<string, string> CopyCustom(ItemDrop.ItemData item)
        {
            Dictionary<string, string> copy = new Dictionary<string, string>();
            if (item?.m_customData == null)
            {
                return copy;
            }

            foreach (KeyValuePair<string, string> pair in item.m_customData)
            {
                if (!string.IsNullOrEmpty(pair.Value))
                {
                    copy[pair.Key] = pair.Value;
                }
            }

            return copy;
        }

        public static void MergeCustom(ItemDrop.ItemData item, Dictionary<string, string> from)
        {
            if (item == null || from == null || from.Count == 0)
            {
                return;
            }

            if (item.m_customData == null)
            {
                item.m_customData = new Dictionary<string, string>();
            }

            foreach (KeyValuePair<string, string> pair in from)
            {
                item.m_customData[pair.Key] = pair.Value;
            }
        }

        public static ItemDrop.ItemData FindLanternAt(Inventory inventory, Vector2i pos, int variant)
        {
            if (inventory == null)
            {
                return null;
            }

            if (pos.x >= 0)
            {
                ItemDrop.ItemData at = inventory.GetItemAt(pos.x, pos.y);
                if (IsLantern(at))
                {
                    return at;
                }
            }

            List<ItemDrop.ItemData> items = inventory.m_inventory;
            if (items == null)
            {
                return null;
            }

            for (int i = 0; i < items.Count; i++)
            {
                ItemDrop.ItemData item = items[i];
                if (IsLantern(item) && item.m_variant == variant)
                {
                    return item;
                }
            }

            for (int i = 0; i < items.Count; i++)
            {
                if (IsLantern(items[i]))
                {
                    return items[i];
                }
            }

            return null;
        }

        public static bool IsLantern(ItemDrop.ItemData item)
        {
            if (item?.m_shared == null)
            {
                return false;
            }

            ItemDrop.ItemData.ItemType type = item.m_shared.m_itemType;
            if (type == ItemDrop.ItemData.ItemType.Ammo || type == ItemDrop.ItemData.ItemType.AmmoNonEquipable)
            {
                return false;
            }

            if (item.m_shared.m_name == "$item_hiplantern")
            {
                return true;
            }

            if (item.m_dropPrefab != null && item.m_dropPrefab.name == "HipLantern")
            {
                return true;
            }

            Lookup();
            if (_isLantern == null)
            {
                return false;
            }

            try
            {
                _one[0] = item;
                return (bool)_isLantern.Invoke(null, _one);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool LightOn(ItemDrop.ItemData item)
        {
            Lookup();
            if (_lightOn != null && item != null)
            {
                try
                {
                    _one[0] = item;
                    return (bool)_lightOn.Invoke(null, _one);
                }
                catch (Exception)
                {
                }
            }

            if (item?.m_customData != null)
            {
                foreach (KeyValuePair<string, string> pair in item.m_customData)
                {
                    string json = pair.Value;
                    if (string.IsNullOrEmpty(json) || json.IndexOf("lightEnabled", StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }

                    return json.IndexOf("\"lightEnabled\":false", StringComparison.Ordinal) < 0
                        && json.IndexOf("\"lightEnabled\": false", StringComparison.Ordinal) < 0;
                }
            }

            return item == null || item.m_variant != 1;
        }

        public static ItemDrop.ItemData EquippedLantern(Player player)
        {
            if (player == null)
            {
                return null;
            }

            Lookup();
            if (_equipped != null)
            {
                try
                {
                    _one[0] = player;
                    if (_equipped.Invoke(null, _one) is ItemDrop.ItemData fromHip)
                    {
                        return fromHip;
                    }
                }
                catch (Exception)
                {
                }
            }

            Inventory inventory = player.GetInventory();
            List<ItemDrop.ItemData> items = inventory == null ? null : inventory.m_inventory;
            if (items == null)
            {
                return null;
            }

            for (int i = 0; i < items.Count; i++)
            {
                ItemDrop.ItemData item = items[i];
                if (item != null && item.m_equipped && IsLantern(item))
                {
                    return item;
                }
            }

            return null;
        }

        public static void ResetMagicTotals(Player player)
        {
            Plugin.ResetMagicTotals(player);
        }

        static void Lookup()
        {
            if (_lookedUp)
            {
                return;
            }

            Type lantern = Mods.Type("HipLantern.LanternItem");
            if (lantern == null)
            {
                return;
            }

            _lookedUp = true;
            _isLantern = AccessTools.Method(lantern, "IsLanternItem", new[] { typeof(ItemDrop.ItemData) })
                ?? AccessTools.Method(lantern, "IsLanternItem");
            _lightOn = AccessTools.Method(lantern, "IsLightEnabled", new[] { typeof(ItemDrop.ItemData) })
                ?? AccessTools.Method(lantern, "IsLightEnabled");
            _equipped = AccessTools.Method(lantern, "GetEquippedLantern", new[] { typeof(Player) })
                ?? AccessTools.Method(lantern, "GetEquippedLantern");
        }
    }

    internal static class Keys
    {
        const string LightHint = "required for EpicLoot magic";
        static Type _hipType;
        static FieldInfo _lightField;
        static FieldInfo _heatField;
        static PropertyInfo _lightValue;
        static PropertyInfo _heatValue;
        static string _lightText;
        static string _heatText;
        static object _lightCached;
        static object _heatCached;
        static object _fileLight;
        static object _fileHeat;
        static bool _fileLookedUp;

        public static string Light()
        {
            return Read(ref _lightField, ref _lightValue, ref _lightCached, ref _lightText, "Toggle lantern shortcut", "H");
        }

        public static string Heat()
        {
            return Read(ref _heatField, ref _heatValue, ref _heatCached, ref _heatText, "Toggle lantern heat shortcut", "LeftShift + H");
        }

        public static string EquipHint()
        {
            return "Lantern off — " + Light() + ": low / bright / off (" + LightHint + "), " + Heat() + ": heat";
        }

        public static void AppendTooltip(ItemDrop.ItemData item, ref string text)
        {
            if (!Lit.IsLantern(item) || string.IsNullOrEmpty(text) || text.IndexOf(LightHint, StringComparison.Ordinal) >= 0)
            {
                return;
            }

            text += "\n\n<color=#ffc078>Press " + Light() + " to cycle low / bright / off (" + LightHint + ")</color>\n<color=#ff9e7a>Press " + Heat() + " to turn on heat</color>";
        }

        static string Read(ref FieldInfo field, ref PropertyInfo value, ref object cached, ref string text, string configName, string fallback)
        {
            Lookup();
            object shortcut = FromEntry(ref field, ref value);
            if (shortcut == null)
            {
                shortcut = FromConfigFile(configName);
            }

            if (ReferenceEquals(shortcut, cached) && !string.IsNullOrEmpty(text))
            {
                return text;
            }

            cached = shortcut;
            text = Format(shortcut);
            return string.IsNullOrEmpty(text) ? fallback : text;
        }

        static object FromEntry(ref FieldInfo field, ref PropertyInfo value)
        {
            object entry = field == null ? null : field.GetValue(null);
            if (entry == null)
            {
                return null;
            }

            if (value == null)
            {
                value = entry.GetType().GetProperty("Value");
            }

            return value == null ? null : value.GetValue(entry, null);
        }

        static object FromConfigFile(string configName)
        {
            if (string.Equals(configName, "Toggle lantern shortcut", StringComparison.Ordinal) && _fileLight != null)
            {
                return _fileLight;
            }

            if (string.Equals(configName, "Toggle lantern heat shortcut", StringComparison.Ordinal) && _fileHeat != null)
            {
                return _fileHeat;
            }

            if (_fileLookedUp || _hipType == null)
            {
                return configName.IndexOf("heat", StringComparison.OrdinalIgnoreCase) >= 0 ? _fileHeat : _fileLight;
            }

            FieldInfo instanceField = AccessTools.Field(_hipType, "instance");
            object instance = instanceField == null ? null : instanceField.GetValue(null);
            ConfigFile config = null;
            try
            {
                config = (instance as BaseUnityPlugin)?.Config;
            }
            catch (Exception)
            {
            }

            if (config == null)
            {
                return null;
            }

            _fileLookedUp = true;
            foreach (KeyValuePair<ConfigDefinition, ConfigEntryBase> pair in config)
            {
                if (pair.Key == null || pair.Value == null)
                {
                    continue;
                }

                if (string.Equals(pair.Key.Key, "Toggle lantern shortcut", StringComparison.Ordinal))
                {
                    _fileLight = pair.Value.BoxedValue;
                }
                else if (string.Equals(pair.Key.Key, "Toggle lantern heat shortcut", StringComparison.Ordinal))
                {
                    _fileHeat = pair.Value.BoxedValue;
                }
            }

            return configName.IndexOf("heat", StringComparison.OrdinalIgnoreCase) >= 0 ? _fileHeat : _fileLight;
        }

        static string Format(object shortcut)
        {
            if (shortcut == null)
            {
                return null;
            }

            if (shortcut is KeyboardShortcut keys)
            {
                if (keys.MainKey == KeyCode.None)
                {
                    return null;
                }

                string main = KeyName(keys.MainKey);
                string first = null;
                int extra = 0;
                foreach (KeyCode modifier in keys.Modifiers)
                {
                    string name = KeyName(modifier);
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    if (first == null)
                    {
                        first = name;
                    }

                    extra++;
                    if (extra > 1)
                    {
                        break;
                    }
                }

                if (first == null)
                {
                    return main;
                }

                if (extra == 1)
                {
                    return first + " + " + main;
                }

                List<string> parts = new List<string>(4);
                foreach (KeyCode modifier in keys.Modifiers)
                {
                    string name = KeyName(modifier);
                    if (!string.IsNullOrEmpty(name))
                    {
                        parts.Add(name);
                    }
                }

                parts.Add(main);
                return string.Join(" + ", parts.ToArray());
            }

            string text = shortcut.ToString();
            return string.IsNullOrEmpty(text) || text == "None" ? null : text.Replace("LeftShift", "Shift").Replace("RightShift", "Shift").Replace("LeftAlt", "Alt").Replace("RightAlt", "Alt").Replace("LeftControl", "Ctrl").Replace("RightControl", "Ctrl");
        }

        static string KeyName(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.LeftShift:
                case KeyCode.RightShift:
                    return "Shift";
                case KeyCode.LeftAlt:
                case KeyCode.RightAlt:
                case KeyCode.AltGr:
                    return "Alt";
                case KeyCode.LeftControl:
                case KeyCode.RightControl:
                    return "Ctrl";
                default:
                    return key.ToString();
            }
        }

        static void Lookup()
        {
            if (_lightField != null && _heatField != null)
            {
                return;
            }

            _hipType = Mods.Type("HipLantern.HipLantern");
            if (_hipType == null)
            {
                return;
            }

            _lightField = AccessTools.Field(_hipType, "toggleLanternShortcut");
            _heatField = AccessTools.Field(_hipType, "toggleLanternHeatShortcut");
        }
    }

    [HarmonyPatch]
    internal static class LanternTooltip
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
                new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) });
        }

        [HarmonyPriority(Priority.Last)]
        static void Postfix(ItemDrop.ItemData item, ref string __result)
        {
            Keys.AppendTooltip(item, ref __result);
        }
    }

    internal static class HideDarkLanternMagic
    {
        static bool _applied;

        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null)
            {
                return;
            }

            MethodInfo method = Mods.Method("EpicLoot.PlayerExtensions", "GetMagicEquipment");
            if (method == null)
            {
                return;
            }

            harmony.Patch(method, postfix: new HarmonyMethod(typeof(HideDarkLanternMagic), nameof(Postfix)));
            _applied = true;
        }

        static void Postfix(List<ItemDrop.ItemData> __result)
        {
            if (!Plugin.HideLanternMagic || Plugin.EnchantsOnlyWhileLit == null || !Plugin.EnchantsOnlyWhileLit.Value || __result == null)
            {
                return;
            }

            for (int i = __result.Count - 1; i >= 0; i--)
            {
                if (Lit.IsLantern(__result[i]))
                {
                    __result.RemoveAt(i);
                }
            }
        }
    }
}
