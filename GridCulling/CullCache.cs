using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using Sandbox.ModAPI;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;

namespace Storm.GridCulling
{
    /// <summary>
    /// Tracks a grids visible/not visible cells for culling; not really a "cache" in itself but names are hard, okay?
    /// This stuff was claude.ai assisted.
    /// </summary>
    sealed class CullCache
    {
        readonly IMyCubeGrid _grid;
        readonly HashSet<Vector3I> _dirty = new HashSet<Vector3I>();
        readonly HashSet<Vector3I> _interior = new HashSet<Vector3I>();
        readonly HashSet<Vector3I> _seeds = new HashSet<Vector3I>();
        readonly HashSet<Vector3I> _escaped = new HashSet<Vector3I>();
        readonly HashSet<Vector3I> _visited = new HashSet<Vector3I>();
        readonly HashSet<Vector3I> _changed = new HashSet<Vector3I>();
        readonly HashSet<Vector3I> _room = new HashSet<Vector3I>();
        readonly Stack<Vector3I> _stack = new Stack<Vector3I>();

        readonly Dictionary<MyDefinitionId, bool> _seeThroughCache = new Dictionary<MyDefinitionId, bool>(MyDefinitionId.Comparer);
        readonly HashSet<string> _forceSeeThrough = new HashSet<string>();
        readonly HashSet<string> _forceOpaque = new HashSet<string>();

        public CullCache(IMyCubeGrid grid)
        {
            _grid = grid;
        }

        public void MarkDirty(IMySlimBlock b)
        {
            Vector3I min = b.Min;
            Vector3I max = b.Max;
            for (var it = new Vector3I_RangeIterator(ref min, ref max); it.IsValid(); it.MoveNext())
            {
                _dirty.Add(it.Current);
            }
        }

        /// <summary>Check if position is on grid border</summary>
        bool IsOutside(Vector3I c) => Vector3I.Max(c, _grid.Min) != c || Vector3I.Min(c, _grid.Max) != c;

        /// <summary>Check face solid-ness of a base block and direction</summary>
        bool CanPass(Vector3I a, Vector3I d)
        {
            Vector3I b = a + d;
            return !IsFaceSolid(_grid.GetCubeBlock(a), a, d) && !IsFaceSolid(_grid.GetCubeBlock(b), b, -d);
        }

        /// <summary>Update the cull cache based on dirty cells</summary>
        /// <param name="recheck">The cells that updated and should be checked with <see cref="IsVisible(IMySlimBlock)"/></param>
        public void Update(HashSet<IMySlimBlock> recheck)
        {
            _changed.Clear();
            _escaped.Clear();
            _seeds.Clear();

            foreach (var c in _dirty)
            {
                _seeds.Add(c);
                foreach (var d in Base6Directions.IntDirections)
                {
                    var n = c + d;
                    _seeds.Add(n);
                    bool ci = _interior.Contains(c);
                    bool ni = _interior.Contains(n);
                    if (ci != ni && CanPass(c, d))
                        _stack.Push(ci ? c : n);
                }
            }
            while (_stack.Count > 0)
            {
                var c = _stack.Pop();
                if (!_interior.Remove(c)) continue;
                _changed.Add(c);
                foreach (var d in Base6Directions.IntDirections)
                    if (_interior.Contains(c + d) && CanPass(c, d))
                        _stack.Push(c + d);
            }

            foreach (var seed in _seeds)
                TryEscape(seed);

            _changed.UnionWith(_dirty);
            foreach (var c in _changed)
            {
                AddBlock(c, recheck);
                foreach (var d in Base6Directions.IntDirections)
                    AddBlock(c + d, recheck);
            }
            _dirty.Clear();
        }

        /// <summary>Update the cull based on the camera; sort of like adding another "source" of the outside</summary>
        public void UpdateCamera(Vector3I cam, bool gridChanged, HashSet<IMySlimBlock> recheck)
        {
            if (!gridChanged)
            {
                if (_room.Contains(cam)) return;
                if (_room.Count == 0 && !_interior.Contains(cam)) return;
            }

            AddAround(_room, recheck);
            _room.Clear();

            if (_interior.Contains(cam))
            {
                _room.Add(cam);
                _stack.Push(cam);
                while (_stack.Count > 0)
                {
                    var c = _stack.Pop();
                    foreach (var d in Base6Directions.IntDirections)
                        if (_interior.Contains(c + d) && CanPass(c, d) && _room.Add(c + d))
                            _stack.Push(c + d);
                }
            }
            AddAround(_room, recheck);
        }

        /// <summary>Try finding a way out-- semi grid fill</summary>
        void TryEscape(Vector3I seed)
        {
            if (IsOutside(seed) || _interior.Contains(seed) || _escaped.Contains(seed)) return;

            _visited.Clear();
            _stack.Clear();
            _visited.Add(seed);
            _stack.Push(seed);

            Vector3I outward = Vector3I.Up;
            int best = int.MaxValue;
            foreach (var d in Base6Directions.IntDirections)
            {
                var e = Vector3I.Max(d * (_grid.Max - seed), d * (_grid.Min - seed));
                int dist = e.X + e.Y + e.Z;
                if (dist < best)
                {
                    best = dist;
                    outward = d;
                }
            }

            while (_stack.Count > 0)
            {
                var c = _stack.Pop();
                for (int i = 0; i <= 6; i++)
                {
                    var d = i < 6 ? Base6Directions.IntDirections[i] : outward;
                    if (i < 6 && d == outward) continue;
                    if (!CanPass(c, d)) continue;
                    var n = c + d;
                    if (IsOutside(n) || _escaped.Contains(n))
                    {
                        _escaped.UnionWith(_visited);
                        _stack.Clear();
                        return;
                    }
                    if (_visited.Add(n)) _stack.Push(n);
                }
            }

            _interior.UnionWith(_visited);
            _changed.UnionWith(_visited);
        }

        /// <summary>Try to add a block to the output changed set</summary>
        void AddBlock(Vector3I c, HashSet<IMySlimBlock> set)
        {
            var b = _grid.GetCubeBlock(c);
            if (b != null) set.Add(b);
        }

        /// <summary>Try to add a blocks to the output changed set; also includes each cells' neighbors</summary>
        void AddAround(HashSet<Vector3I> cells, HashSet<IMySlimBlock> set)
        {
            foreach (var c in cells)
            {
                AddBlock(c, set);
                foreach (var d in Base6Directions.IntDirections)
                    AddBlock(c + d, set);
            }
        }

        /// <summary>Whether this cell is considered outside (with the checking for the camera "room" as well)</summary>
        bool IsWet(Vector3I c) => !_interior.Contains(c) || _room.Contains(c);

        /// <summary>Whether this block is visible according to the current cull cache state</summary>
        public bool IsVisible(IMySlimBlock b)
        {
            Vector3I min = b.Min;
            Vector3I max = b.Max;
            for (var it = new Vector3I_RangeIterator(ref min, ref max); it.IsValid(); it.MoveNext())
            {
                var c = it.Current;
                if (IsWet(c)) return true;
                foreach (var d in Base6Directions.IntDirections)
                {
                    var n = c + d;
                    if (IsWet(n) && !IsFaceSolid(_grid.GetCubeBlock(n), n, -d))
                        return true;
                }
            }
            return false;
        }

        /// <summary>Whether this block is see-through</summary>
        bool IsSeeThrough(MyCubeBlockDefinition def)
        {
            bool res;
            if (_seeThroughCache.TryGetValue(def.Id, out res)) return res;

            string name = def.Id.SubtypeName;
            res = !_forceOpaque.Contains(name) && (_forceSeeThrough.Contains(name) || name.Contains("Window") || name.Contains("Glass"));
            _seeThroughCache[def.Id] = res;
            return res;
        }

        /// <summary>Whether a cell and direction is "solid" (airtight + not see-through)</summary>
        bool IsFaceSolid(IMySlimBlock b, Vector3I cell, Vector3I dir)
        {
            if (b == null || !b.IsFullIntegrity) return false;


            var def = (MyCubeBlockDefinition)b.BlockDefinition;
            if (IsSeeThrough(def)) return false;
            if (def.IsAirTight.HasValue) return def.IsAirTight.Value;

            Matrix m;
            b.Orientation.GetMatrix(out m);
            Matrix inv = Matrix.Transpose(m);

            Vector3I localCell = Vector3I.Round(Vector3.TransformNormal((Vector3)(cell - b.Position), inv)) + def.Center;
            Vector3I localDir = Vector3I.Round(Vector3.TransformNormal((Vector3)dir, inv));

            Dictionary<Vector3I, MyCubeBlockDefinition.MyCubePressurizationMark> faces;
            MyCubeBlockDefinition.MyCubePressurizationMark mark;
            return def.IsCubePressurized.TryGetValue(localCell, out faces) && faces.TryGetValue(localDir, out mark) && mark == MyCubeBlockDefinition.MyCubePressurizationMark.PressurizedAlways;
        }
    }
}
