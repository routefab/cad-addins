// Tells the vault window when the selection in a SolidWorks assembly changes, so that the component picked in the
// SolidWorks tree (or on the model) can be picked in the vault tree too.
//
// SolidWorks gives selection notices per document, so the watch listens to the active assembly and moves on when
// another document becomes active. It only says "something changed": the vault window reads the selection itself, a
// moment later (VaultPane.Follow), because nothing should be asked of SolidWorks in the middle of its own notice.
using System;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace LaserCAM.SolidWorks
{
    sealed class SelectionWatch : IDisposable
    {
        readonly SldWorks _app;
        readonly Action _changed;
        // The handlers and the document are kept in fields: a listener that nothing holds is dropped by .NET, and the
        // notices would stop without a word.
        readonly DSldWorksEvents_ActiveModelDocChangeNotifyEventHandler _onActive;
        readonly DAssemblyDocEvents_UserSelectionPostNotifyEventHandler _onPicked;
        readonly DAssemblyDocEvents_NewSelectionNotifyEventHandler _onNew;
        readonly DAssemblyDocEvents_DestroyNotify2EventHandler _onClosed;
        AssemblyDoc _asm;

        public SelectionWatch(ISldWorks sw, Action changed)
        {
            _app = (SldWorks)sw;
            _changed = changed;
            _onActive = () => { Attach(); return 0; };
            _onPicked = () => Tell();
            _onNew = () => Tell();
            _onClosed = reason => { Detach(); return 0; };
            _app.ActiveModelDocChangeNotify += _onActive;
            Attach();
        }

        int Tell()
        {
            try { _changed(); } catch (Exception ex) { Log.Write("vault window: selection notice: " + ex.Message); }
            return 0;
        }

        /// <summary>Listens to the assembly that is active now instead of the document before.</summary>
        void Attach()
        {
            try
            {
                Detach();
                var model = _app.ActiveDoc as IModelDoc2;
                if (model == null || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY) return;
                _asm = (AssemblyDoc)model;
                _asm.UserSelectionPostNotify += _onPicked;
                _asm.NewSelectionNotify += _onNew;
                _asm.DestroyNotify2 += _onClosed;
                Log.Write("vault window: follows the selection in " + model.GetTitle());
            }
            catch (Exception ex) { Log.Write("vault window: the selection of the active document is not followed: " + ex.Message); }
        }

        void Detach()
        {
            if (_asm == null) return;
            try { _asm.UserSelectionPostNotify -= _onPicked; _asm.NewSelectionNotify -= _onNew; _asm.DestroyNotify2 -= _onClosed; } catch { }
            _asm = null;
        }

        public void Dispose()
        {
            try { _app.ActiveModelDocChangeNotify -= _onActive; } catch { }
            Detach();
        }
    }
}
