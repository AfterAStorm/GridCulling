using Sandbox.Definitions;
using Sandbox.ModAPI;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;

namespace Storm.GridCulling
{
    /// <summary>
    /// A client only grid culling system, written by yours truly
    /// I'm basing some code off of pre-existing https://steamcommunity.com/sharedfiles/filedetails/?id=3237260730
    /// If you look at its data, it has some... interesting files
    /// </summary>
    [MySessionComponentDescriptor(MyUpdateOrder.BeforeSimulation)]
    sealed class GridCulling : MySessionComponentBase
    {

        struct DirtyWork
        {
            public IMyCubeGrid Grid;
            public IMySlimBlock Block;
        }

        readonly ConcurrentQueue<DirtyWork> _dirtyGrids = new ConcurrentQueue<DirtyWork>();
        readonly List<IMySlimBlock> _blockCache = new List<IMySlimBlock>();
        readonly ConcurrentDictionary<IMyCubeGrid, CullCache> _culls = new ConcurrentDictionary<IMyCubeGrid, CullCache>();
        bool _running;

        object _camLock = new object();
        Vector3D _camPos;

        bool IsClient() => !MyAPIGateway.Utilities.IsDedicated;

        private void Log(string message)
        {
            MyLog.Default.WriteLineAndConsole($"[GridCulling]: {message}");
        }

        public override void LoadData()
        {
            base.LoadData();
            if (!IsClient()) return;

            _running = true;

            MyAPIGateway.Entities.OnEntityAdd += OnEntityAdd;
            // removed is a part of OnClose
            MyAPIGateway.Parallel.StartBackground(Process);
        }

        protected override void UnloadData()
        {
            base.UnloadData();
            if (!IsClient()) return;

            _running = false;

            MyAPIGateway.Entities.OnEntityAdd -= OnEntityAdd;
        }

        private void Process()
        {
            DirtyWork work;
            CullCache cache;
            var changed = new HashSet<IMySlimBlock>();
            var touched = new HashSet<IMyCubeGrid>();
            while (_running)
            {
                touched.Clear();
                while (_dirtyGrids.TryDequeue(out work))
                {
                    if (_culls.TryGetValue(work.Grid, out cache))
                    {
                        cache.MarkDirty(work.Block);
                        touched.Add(work.Grid);
                    }
                }

                Vector3D camPos;
                lock (_camLock) camPos = _camPos;

                foreach (var pair in _culls)
                {
                    var grid = pair.Key;
                    if (grid.MarkedForClose || grid.Closed) continue;

                    changed.Clear();
                    bool dirty = touched.Contains(grid);
                    if (dirty) pair.Value.Update(changed);
                    pair.Value.UpdateCamera(grid.WorldToGridInteger(camPos), dirty, changed);

                    foreach (var block in changed)
                    {
                        var cell = block.Position;
                        bool visible = pair.Value.IsVisible(block);
                        SetVisible(block, visible);
                    }
                }
                MyAPIGateway.Parallel.Sleep(10);
            }
            _culls.Clear();
        }

        /*bool IsNeighborObstructing(IMySlimBlock block, IMySlimBlock neighbor)
        {
            // might not hide model when not built or damaged
            if (!neighbor.IsFullIntegrity)
            {
                return false;
            }
            var neighborDef = (MyCubeBlockDefinition)neighbor.BlockDefinition;
            bool? fullAirTightness = neighborDef.IsAirTight;
            if (fullAirTightness.HasValue)
            {
                // airtightness is a form of "probably has transparency", so if the whole block isnt, it mustn't be, right?
                if (fullAirTightness.Value == true)
                    return true; // fully airtight, we can ignore this
                // fully not airtight, we can call it quits
                return false;
            }
            var neighborMountPoints = neighborDef.MountPoints;

            var dir = neighbor.Position - block.Position;
            Quaternion rot;
            neighbor.Orientation.GetQuaternion(out rot);
            foreach (var mp in neighborMountPoints)
            {
                if (!Vector3I.BoxContains(block.Min, block.Max, (Vector3I)(rot * mp.Normal + neighbor.Position)))
                    continue; // not the mp we are looking for
                Vector3I mpSize = Vector3I.Abs(Vector3I.Round(mp.End - mp.Start));
                Log($"valid mountpoint: {block} neighbor {neighbor} {mpSize} {mp.PressurizedWhenOpen} {mp.PressurizedWhenClosed}");
                if (mpSize.X + mpSize.Y + mpSize.Z != 2 || (!mp.PressurizedWhenOpen))
                {
                    return false; // isn't full mountpoint
                }

            }

            return true;
        }*/

        private void OnEntityAdd(IMyEntity obj)
        {
            if (!(obj is IMyCubeGrid))
                return;
            IMyCubeGrid grid = (IMyCubeGrid)obj;
            if (grid.Physics == null) // don't do culling on projections... i guess?
                return;
            // Log($"Grid added: {grid}");

            var c = new CullCache(grid);
            _culls[grid] = c;
            grid.GetBlocks(_blockCache);
            foreach (var b in _blockCache)
                c.MarkDirty(b);
            grid.OnBlockAdded += MarkDirty; // doesn't call OnBlockAdded on paste, game load, new grid, grid split
            grid.OnBlockRemoved += MarkDirty; // called twice on split... for whatever reason
            grid.OnBlockIntegrityChanged += MarkDirty;
            grid.OnMarkForClose += OnGridMarkForClose;
        }

        private void MarkDirty(IMySlimBlock block)
        {
            _dirtyGrids.Enqueue(new DirtyWork()
            {
                Grid = block.CubeGrid,
                Block = block
            });
        }

        private void OnGridMarkForClose(IMyEntity obj)
        {
            IMyCubeGrid grid = obj as IMyCubeGrid;
            if (grid != null)
                _culls.Remove(grid);
        }

        private void SetVisible(IMySlimBlock block, bool visible)
        {
            IMyCubeBlock fat = block.FatBlock;
            if (fat == null)
                return; // the game actually culls armor blocks since they're like... baked into a single mesh
            fat.Visible = visible;
        }

        public override void UpdateBeforeSimulation()
        {
            base.UpdateBeforeSimulation();
            var cam = MyAPIGateway.Session?.Camera;
            if (cam != null)
                lock (_camLock) _camPos = cam.Position;
        }
    }
}
