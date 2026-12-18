using System;
using System.Collections.Generic;
using System.Linq;
using BoomerangFoo.Patches;
using BoomerangFoo.UI;
using UnityEngine;

namespace BoomerangFoo.Controls
{
    // D-pad right (or E for the keyboard player) locks a human player's current powerups; pressing it again unlocks.
    // While locked:
    // - pickups are ignored, so they stay on the map for others
    // - nothing else can add a powerup either (Player.StartPowerup is skipped), so nothing gets pushed out
    // - discarding is off
    // - every round starts with the locked set again, whatever the game or mode would have given
    // - if something else clears them mid-round (e.g. Juggernaut changing hands), they're put back on the next frame
    // Powerups still get used up as normal during a round (a shield breaking, a decoy going off).
    // Locks last until unlocked, and are cleared when a new match starts.
    public static class PowerupLock
    {
        // playerID -> the powerups locked in, oldest first
        private static readonly Dictionary<int, List<PowerupType>> locked = [];
        // Locked players whose powerups something else cleared mid-round; restored on the next frame
        private static readonly HashSet<int> pendingRestore = [];
        private static bool restoring = false;
        private static bool failed = false;
        private static bool loggedIgnoredPickup = false;
        private static bool loggedBlockedPowerup = false;
        private static readonly bool powerupIsComponent = typeof(Component).IsAssignableFrom(typeof(Powerup));

        public static void Activate()
        {
            PatchGameManager.OnPostUpdate += Update;
            PatchGameManager.OnPreStartMatch += gameManager =>
            {
                locked.Clear();
                pendingRestore.Clear();
            };
            PatchPlayer.OnLateSpawnIn += Restore;
            PatchPlayer.OnPostClearPowerups += Cleared;
            PatchPlayer.BlockStartPowerup = Blocks;
            PatchPlayer.IgnorePickup = Ignores;
        }

        public static bool IsLocked(Player player)
        {
            return player != null && locked.ContainsKey(player.playerID);
        }

        private static void Update(GameManager gameManager)
        {
            if (failed || gameManager.gameState != GameManager.GameState.Playing) return;

            try
            {
                List<Player> humans = gameManager.players.Where(player => player != null && !CommonFunctions.IsBot(player)).ToList();
                foreach (Player player in humans)
                {
                    if (player.actorState == Actor.ActorState.Dead) continue;
                    if (pendingRestore.Remove(player.playerID)) Restore(player);
                    if (PowerupDiscard.Pressed(player, humans.Count, Rewired.KeyboardKeyCode.E, KeyCode.E, gamepad => gamepad.dPad.right.justPressed))
                    {
                        Toggle(player);
                    }
                }
            }
            catch (Exception e)
            {
                failed = true;
                BoomerangFoo.Logger.LogError($"Powerup lock failed and was turned off: {e}");
            }
        }

        private static void Toggle(Player player)
        {
            if (locked.Remove(player.playerID))
            {
                BoomerangFoo.Logger.LogInfo($"P{player.playerID + 1} unlocked their powerups");
                return;
            }

            List<PowerupType> powerups = PowerupHud.OrderedPowerups(player);
            locked[player.playerID] = powerups;
            BoomerangFoo.Logger.LogInfo($"P{player.playerID + 1} locked their powerups: {(powerups.Count > 0 ? string.Join(", ", powerups) : "none")}");
        }

        // Something else cleared a locked player's powerups (e.g. Juggernaut handing out its set); put them back next frame
        private static void Cleared(Player player)
        {
            if (!restoring && IsLocked(player)) pendingRestore.Add(player.playerID);
        }

        // At the start of every round, after the game and the mode have handed out powerups, put the locked set back
        private static void Restore(Player player)
        {
            if (player == null) return;
            pendingRestore.Remove(player.playerID);
            if (!locked.TryGetValue(player.playerID, out List<PowerupType> powerups)) return;
            if (PowerupHud.OrderedPowerups(player).SequenceEqual(powerups)) return;

            try
            {
                restoring = true;
                player.ClearPowerups();
                foreach (PowerupType powerup in powerups)
                {
                    player.StartPowerup(powerup);
                }
            }
            catch (Exception e)
            {
                BoomerangFoo.Logger.LogError($"Powerup lock: could not restore P{player.playerID + 1}'s powerups: {e}");
            }
            finally
            {
                restoring = false;
            }
        }

        // Runs inside the game's own code, so it must never throw
        private static bool Blocks(Player player, PowerupType powerup)
        {
            if (restoring || !IsLocked(player)) return false;
            if (!loggedBlockedPowerup)
            {
                loggedBlockedPowerup = true;
                BoomerangFoo.Logger.LogInfo($"Powerup lock: P{player.playerID + 1} is locked, so {powerup} wasn't added");
            }
            return true;
        }

        // A powerup pickup touched by a locked player is left where it is
        // Runs inside the game's collision code, so it must never throw
        private static bool Ignores(Player player, Collider2D collider)
        {
            if (!powerupIsComponent || collider == null || !IsLocked(player)) return false;
            try
            {
                if (collider.GetComponentInParent(typeof(Powerup)) == null) return false;
            }
            catch (Exception)
            {
                return false;
            }

            if (!loggedIgnoredPickup)
            {
                loggedIgnoredPickup = true;
                BoomerangFoo.Logger.LogInfo($"Powerup lock: P{player.playerID + 1} is locked, so the pickup stays on the map");
            }
            return true;
        }
    }
}
