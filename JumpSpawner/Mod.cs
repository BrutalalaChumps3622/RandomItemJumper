using System.Collections.Generic;
using BoneLib;
using BoneLib.BoneMenu;
using Il2CppSLZ.Marrow.Data;
using Il2CppSLZ.Marrow.Pool;
using Il2CppSLZ.Marrow.Warehouse;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(JumpSpawner.Mod), "JumpSpawner", "1.2.0", "you")]
[assembly: MelonGame("Stress Level Zero", "BONELAB")]

namespace JumpSpawner
{
    public class Mod : MelonMod
    {
        private class Entry
        {
            public string Barcode;
            public bool IsGun;
            public bool IsNpc;
            public bool IsModded;
        }

        // Everything found in the game's warehouse, and the filtered list we actually pick from
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly List<string> _candidates = new List<string>();
        private bool _dirty = true;

        private readonly System.Random _rng = new System.Random();

        private bool _wasGrounded = true;
        private float _nextAllowed;
        private const float Cooldown = 1f;

        // Jump / landing detection
        private const float MinRiseSpeed = 0.75f;      // must be moving up at least this fast (m/s) to count as a jump
        private const float LandingBlockTime = 0.4f;   // no spawns for this long after touching the ground
        private float _lastHeadY;
        private bool _hasLastHeadY;
        private float _lastLandTime = -10f;

        // Settings (changed from the BoneMenu)
        private bool _enabled = true;
        private int _itemsPerJump = 1;
        private float _spawnDistance = 1.5f;

        private bool _spawnGuns = true;
        private bool _spawnNpcs = true;
        private bool _spawnOther = true;
        private bool _includeModded = false;

        public override void OnInitializeMelon()
        {
            BuildMenu();
        }

        private void BuildMenu()
        {
            Page page = Page.Root.CreatePage("Jump Spawner", Color.cyan);

            page.CreateBool("Enabled", Color.green, _enabled, v => _enabled = v);
            page.CreateInt("Items Per Jump", Color.white, 1, _itemsPerJump, 1, 10, v => _itemsPerJump = v);
            page.CreateFloat("Spawn Distance", Color.white, 0.25f, _spawnDistance, 0.5f, 5f, v => _spawnDistance = v);

            Page filter = page.CreatePage("Filter", Color.yellow);
            filter.CreateBool("Guns", Color.white, _spawnGuns, v => { _spawnGuns = v; _dirty = true; });
            filter.CreateBool("NPCs", Color.white, _spawnNpcs, v => { _spawnNpcs = v; _dirty = true; });
            filter.CreateBool("Props / Other", Color.white, _spawnOther, v => { _spawnOther = v; _dirty = true; });
            filter.CreateBool("Include Modded Items", Color.magenta, _includeModded, v => { _includeModded = v; _dirty = true; });

            page.CreateFunction("Rebuild Item List", Color.yellow, () => BuildPool());
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            // New level loaded: throw the old lists away, they get rebuilt on the next jump
            _entries.Clear();
            _candidates.Clear();
            _dirty = true;
        }

        private void BuildPool()
        {
            _entries.Clear();
            var tagCounts = new Dictionary<string, int>();

            var crates = AssetWarehouse.Instance.GetCrates();
            foreach (var crate in crates)
            {
                var spawnable = crate.TryCast<SpawnableCrate>();
                if (spawnable == null) continue;

                string palletId = spawnable.Pallet?.Barcode?.ID ?? "";
                bool isModded = !palletId.StartsWith("SLZ.BONELAB");

                // Skip utility items you probably don't want duplicated
                string title = spawnable.Title ?? "";
                if (title.Contains("Spawn Gun")) continue;

                // Sort into guns / NPCs / everything else using the crate's tags
                bool isGun = false;
                bool isNpc = false;
                var tags = spawnable.Tags;
                if (tags != null)
                {
                    foreach (string tag in tags)
                    {
                        if (string.IsNullOrEmpty(tag)) continue;
                        string t = tag.ToLowerInvariant();

                        tagCounts.TryGetValue(t, out int n);
                        tagCounts[t] = n + 1;

                        if (t.Contains("npc")) isNpc = true;
                        else if (t.Contains("gun") || t.Contains("firearm")) isGun = true;
                    }
                }

                _entries.Add(new Entry
                {
                    Barcode = spawnable.Barcode.ID,
                    IsGun = isGun,
                    IsNpc = isNpc,
                    IsModded = isModded
                });
            }

            _dirty = true;
            LoggerInstance.Msg($"JumpSpawner found {_entries.Count} spawnables");

            // Handy for fixing the Guns / NPCs filter if the sorting is off
            foreach (var kv in tagCounts)
                LoggerInstance.Msg($"JumpSpawner tag '{kv.Key}': {kv.Value}");
        }

        private void RebuildCandidates()
        {
            _candidates.Clear();

            foreach (var e in _entries)
            {
                if (e.IsModded && !_includeModded) continue;

                bool allowed = e.IsGun ? _spawnGuns : e.IsNpc ? _spawnNpcs : _spawnOther;
                if (allowed) _candidates.Add(e.Barcode);
            }

            _dirty = false;
        }

        public override void OnUpdate()
        {
            var rig = Player.PhysicsRig;
            if (rig == null || rig.physG == null) return;

            Transform head = Player.Head;
            if (head == null) return;

            // How fast the player is moving up or down right now
            float vy = 0f;
            float dt = Time.deltaTime;
            if (_hasLastHeadY && dt > 0f)
                vy = (head.position.y - _lastHeadY) / dt;
            _lastHeadY = head.position.y;
            _hasLastHeadY = true;

            bool grounded = rig.physG.isGrounded;

            // Remember when we last touched the ground
            if (!_wasGrounded && grounded)
                _lastLandTime = Time.time;

            // A real jump: leave the ground while moving UP, and not just after landing
            bool tookOff = _wasGrounded && !grounded;
            bool movingUp = vy > MinRiseSpeed;
            bool notJustLanded = Time.time - _lastLandTime > LandingBlockTime;

            if (_enabled && tookOff && movingUp && notJustLanded && Time.time >= _nextAllowed)
            {
                _nextAllowed = Time.time + Cooldown;
                SpawnItems();
            }

            _wasGrounded = grounded;
        }

        private void SpawnItems()
        {
            if (_entries.Count == 0) BuildPool();
            if (_dirty) RebuildCandidates();
            if (_candidates.Count == 0) return;

            // In front of the player's head, flattened so it doesn't spawn at the floor or ceiling
            Transform head = Player.Head;
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            Vector3 center = head.position + forward * _spawnDistance;

            for (int i = 0; i < _itemsPerJump; i++)
            {
                // Spread multiple items side by side so they don't spawn inside each other
                float sideOffset = (i - (_itemsPerJump - 1) / 2f) * 0.5f;
                SpawnOne(center + right * sideOffset, Quaternion.LookRotation(-forward));
            }
        }

        private void SpawnOne(Vector3 position, Quaternion rotation)
        {
            string barcode = _candidates[_rng.Next(_candidates.Count)];

            var spawnable = new Spawnable
            {
                crateRef = new SpawnableCrateReference(barcode),
                policyData = null
            };
            AssetSpawner.Register(spawnable);

            AssetSpawner.Spawn(
                spawnable,
                position,
                rotation,
                new Il2CppSystem.Nullable<Vector3>(Vector3.one),
                null,   // parent Transform
                false,
                new Il2CppSystem.Nullable<int>(),
                null,
                null);
        }
    }
}
