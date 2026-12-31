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

        readonly object _camLock = new object();
        Vector3D _camPos;

        bool IsClient() => !MyAPIGateway.Utilities.IsDedicated;

        private void Log(string message)
        {
            MyLog.Default.WriteLineAndConsole($"[GridCulling] {message}");
        }

        public override void LoadData()
        {
            base.LoadData();
            if (!IsClient()) return;

            _running = true;

            MyAPIGateway.Entities.OnEntityAdd += OnEntityAdd;
            // instead of OnEntityRemove, we use grid.OnGridMarkForClose
            MyAPIGateway.Parallel.StartBackground(Process);
            Log("Started processing thread");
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
                        if (work.Block != null)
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
            Log("Stopped processing thread");
        }

        private void OnEntityAdd(IMyEntity obj)
        {
            IMyCubeGrid grid = obj as IMyCubeGrid;
            if (grid == null || grid.Physics == null) // don't do culling on projections or grids w/o physics (e.g. previews, other)
                return;

            var c = new CullCache(grid);
            _blockCache.Clear();
            grid.GetBlocks(_blockCache);
            foreach (var b in _blockCache)
                c.MarkDirty(b); // mark manually circumvent the queueing system
            _blockCache.Clear();
            _dirtyGrids.Enqueue(new DirtyWork()
            {
                Grid = grid
            }); // ask the queueing system for a refresh
            _culls[grid] = c;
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
                return; // the game actually culls armor blocks since they're like... baked into a single mesh; some armor blocks do have a fat block (e.g. armor panel), so they are hidden.. but at what cost?
            fat.Visible = visible;
        }

        public override void UpdateBeforeSimulation()
        {
            base.UpdateBeforeSimulation();
            var cam = MyAPIGateway.Session?.Camera;
            if (cam != null) // i would do this in Draw() but i'm not sure it really matters, the lock shouldn't be held for very long on either step
                lock (_camLock) _camPos = cam.Position;
        }
    }
}
