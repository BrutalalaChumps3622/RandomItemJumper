using System;
using System.Collections.Generic;
using BoneLib;
using Il2CppSLZ.Marrow.Data;
using Il2CppSLZ.Marrow.Pool;
using Il2CppSLZ.Marrow.Warehouse;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(JumpSpawner.Mod), "JumpSpawner", "1.0.0", "you")]
[assembly: MelonGame("Stress Level Zero", "BONELAB")]

namespace JumpSpawner
{
    public class Mod : MelonMod
    {
        private readonly List<string> _barcodes = new List<string>();
        private readonly System.Random _rng = new System.Random();

        private bool _wasGrounded = true;
        private float _nextAllowed;

        private const float SpawnDistance = 1.5f;
        private const float Cooldown = 0.5f;

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            // New level loaded: throw away the old list, it gets rebuilt on the next jump
            _barcodes.Clear();
        }

        private void BuildPool()
        {
            _barcodes.Clear();

            var crates = AssetWarehouse.Instance.GetCrates();
            foreach (var crate in crates)
            {
                var spawnable = crate.TryCast<SpawnableCrate>();
                if (spawnable == null) continue;

                // Base game content only (skips installed mods)
                string palletId = spawnable.Pallet?.Barcode?.ID ?? "";
                if (!palletId.StartsWith("SLZ.BONELAB")) continue;

                // Skip utility items you probably don't want duplicated
                string title = spawnable.Title ?? "";
                if (title.Contains("Spawn Gun")) continue;

                _barcodes.Add(spawnable.Barcode.ID);
            }

            LoggerInstance.Msg($"JumpSpawner pool: {_barcodes.Count} base game spawnables");
        }

        public override void OnUpdate()
        {
            var rig = Player.PhysicsRig;
            if (rig == null || rig.physG == null) return;

            bool grounded = rig.physG.isGrounded;

            // Grounded -> airborne = jump
            if (_wasGrounded && !grounded && Time.time >= _nextAllowed)
            {
                _nextAllowed = Time.time + Cooldown;
                SpawnRandom();
            }

            _wasGrounded = grounded;
        }

        private void SpawnRandom()
        {
            if (_barcodes.Count == 0) BuildPool();
            if (_barcodes.Count == 0) return;

            string barcode = _barcodes[_rng.Next(_barcodes.Count)];

            var spawnable = new Spawnable
            {
                crateRef = new SpawnableCrateReference(barcode),
                policyData = null
            };
            AssetSpawner.Register(spawnable);

            // In front of the player's head, flattened so it doesn't spawn at the floor or ceiling
            Transform head = Player.Head;
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            Vector3 pos = head.position + forward * SpawnDistance;

            AssetSpawner.Spawn(
                spawnable,
                pos,
                Quaternion.LookRotation(-forward),
                new Il2CppSystem.Nullable<Vector3>(Vector3.one),
                null,   // parent Transform (this version of the game has this extra slot)
                false,
                new Il2CppSystem.Nullable<int>(),
                null,
                null);
        }
    }
}
