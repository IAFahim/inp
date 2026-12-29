using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace Inp.UnityHost
{
    [AutoStaticsCleanup]
    public sealed partial class InputFeed : IDisposable
    {
        sealed class Binding
        {
            public InputAction Action;
            public ActionBinding Mapping;
            public InputFeed Feed;
            public InputDevice LastDevice;
            public Vector2 PreviousDelta;
            public bool Active;

            public void Performed(InputAction.CallbackContext context)
            {
                if (Feed.closed || !Feed.focused) return;
                LastDevice = context.control.device;
                var sample = new Sample { Action = Mapping.Action, Contact = Mapping.Contact, Phase = Phase.Value };
                Vector4 value = default;
                switch (Mapping.Shape)
                {
                    case InputShape.Button:
                        if (Active) return;
                        sample.Phase = Phase.Down;
                        break;
                    case InputShape.Pulse:
                        sample.Phase = Phase.Pulse;
                        break;
                    case InputShape.Scalar:
                        value.x = context.ReadValue<float>();
                        break;
                    case InputShape.Vector2:
                        value = context.ReadValue<Vector2>();
                        break;
                    case InputShape.Vector3:
                        value = context.ReadValue<Vector3>();
                        break;
                    case InputShape.Rotation:
                        Quaternion q = context.ReadValue<Quaternion>();
                        value = new Vector4(q.x, q.y, q.z, q.w);
                        break;
                    case InputShape.PointerDelta:
                        Vector2 sum = context.ReadValue<Vector2>();
                        value = sum - PreviousDelta;
                        PreviousDelta = sum;
                        sample.Phase = Phase.Delta;
                        if (value.x == 0 && value.y == 0) return;
                        break;
                }
                sample.X = Quantize(value.x, Mapping.Units);
                sample.Y = Quantize(value.y, Mapping.Units);
                sample.Z = Quantize(value.z, Mapping.Units);
                sample.W = Quantize(value.w, Mapping.Units);
                Active = sample.Phase == Phase.Down || sample.Phase == Phase.Value;
                Feed.Send(sample, nativeCallback: true);
            }

            public void Canceled(InputAction.CallbackContext context)
            {
                if (Mapping.Shape == InputShape.PointerDelta) PreviousDelta = default;
                if (Feed.closed || !Active) return;
                if (LastDevice == null || !LastDevice.added || !LastDevice.enabled || !Feed.focused)
                {
                    Cancel(nativeCallback: true);
                    return;
                }
                Active = false;
                Feed.Send(new Sample
                {
                    Action = Mapping.Action, Contact = Mapping.Contact,
                    Phase = Mapping.Shape == InputShape.Button ? Phase.Up : Phase.Value
                }, nativeCallback: true);
            }

            public void Cancel(bool nativeCallback = false)
            {
                PreviousDelta = default;
                if (!Active) return;
                Active = false;
                Feed.Send(new Sample { Action = Mapping.Action, Contact = Mapping.Contact, Phase = Phase.Cancel }, nativeCallback);
            }
        }

        static int nativeDispatchDepth;

        readonly ushort seat;
        readonly uint generation;
        readonly Action<InputEvent> receive;
        internal Action OnClosed;
        readonly List<Binding> bindings = new List<Binding>();
        readonly Dictionary<InputActionAsset, InputActionAsset> copies = new Dictionary<InputActionAsset, InputActionAsset>();
        bool focused = true;
        bool closed;

        internal InputFeed(InputBindings profile, ushort seat, uint generation, Action<InputEvent> receive,
            PlayerInput player = null, InputDevice device = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            string error = profile.Validate(65536);
            if (error != null) throw new ArgumentException(error);
            if (generation == 0) throw new ArgumentOutOfRangeException(nameof(generation));
            if (seat >= World.MaxSeats) throw new ArgumentOutOfRangeException(nameof(seat));
            if (player != null && device != null) throw new ArgumentException("PlayerInput owns device pairing.");
            this.seat = seat;
            this.generation = generation;
            this.receive = receive ?? throw new ArgumentNullException(nameof(receive));
            try
            {
                InputSystem.onBeforeUpdate += BeginUpdate;
                foreach (var entry in profile.Bindings)
                {
                    InputAction source = entry.Source.action;
                    InputActionAsset asset = source.actionMap.asset;
                    if (player != null) asset = player.actions;
                    else
                    {
                        if (!copies.TryGetValue(asset, out var copy))
                        {
                            copy = Object.Instantiate(asset);
                            copies.Add(asset, copy);
                            if (device != null) copy.devices = new[] { device };
                        }
                        asset = copy;
                    }
                    InputAction action = asset == null ? null : asset.FindAction(source.id);
                    if (action == null) throw new ArgumentException($"No action for GUID {source.id} in this player's asset.");
                    var binding = new Binding { Feed = this, Action = action, Mapping = entry };
                    bindings.Add(binding);
                    action.performed += binding.Performed;
                    action.canceled += binding.Canceled;
                    if (player == null) action.Enable();
                }
                InputSystem.onDeviceChange += DeviceChanged;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public static int Quantize(float value, int units)
        {
            if (float.IsNaN(value)) return 0;
            if (units == 0) return (int)Math.Round(Mathf.Clamp(value, -1, 1) * 32767.0, MidpointRounding.AwayFromZero);
            double scaled = Math.Round((double)value * units, MidpointRounding.AwayFromZero);
            if (scaled > int.MaxValue) return int.MaxValue;
            if (scaled < int.MinValue) return int.MinValue;
            return (int)scaled;
        }

        void BeginUpdate()
        {
            if (closed)
            {
                FinishDeferredRelease();
                return;
            }
            foreach (var binding in bindings) binding.PreviousDelta = default;
        }

        void Send(Sample sample, bool nativeCallback)
        {
            if (nativeCallback) nativeDispatchDepth++;
            try
            {
                receive(new InputEvent { Seat = seat, Generation = generation, Value = sample });
            }
            finally
            {
                if (nativeCallback) nativeDispatchDepth--;
            }
        }

        void DeviceChanged(InputDevice device, InputDeviceChange change)
        {
            if (change != InputDeviceChange.Disconnected && change != InputDeviceChange.Disabled &&
                change != InputDeviceChange.Removed) return;
            CancelBindings(device, nativeCallback: true);
        }

        public void Focus(bool active)
        {
            focused = active;
            if (!active) CancelBindings(null, nativeCallback: false);
        }

        void CancelBindings(InputDevice device, bool nativeCallback)
        {
            Exception failure = null;
            for (int i = 0; i < bindings.Count; i++)
            {
                var binding = bindings[i];
                if (device != null && binding.LastDevice != device) continue;
                try
                {
                    binding.Cancel(nativeCallback);
                }
                catch (Exception problem)
                {
                    failure ??= problem;
                }
            }
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        public void Dispose() => Close(true);

        internal void Retire()
        {
            OnClosed = null;
            Close(false);
        }

        void Close(bool cancel)
        {
            if (closed) return;
            closed = true;
            InputSystem.onDeviceChange -= DeviceChanged;
            foreach (var binding in bindings)
            {
                binding.Action.performed -= binding.Performed;
                binding.Action.canceled -= binding.Canceled;
            }
            try
            {
                if (cancel) Focus(false);
            }
            finally
            {
                bindings.Clear();
                try
                {
                    ReleaseCopies();
                }
                finally
                {
                    Action onClosed = OnClosed;
                    OnClosed = null;
                    onClosed?.Invoke();
                }
            }
        }

        void ReleaseCopies()
        {
            if (copies.Count == 0)
            {
                InputSystem.onBeforeUpdate -= BeginUpdate;
                return;
            }
            if (Application.isPlaying)
            {
                FinishReleaseNextFrame();
                return;
            }
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall += FinishDeferredRelease;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += FinishDeferredRelease;
            UnityEditor.EditorApplication.quitting += FinishDeferredRelease;
#endif
        }

        async void FinishReleaseNextFrame()
        {
            await Awaitable.NextFrameAsync();
            FinishDeferredRelease();
        }

        void FinishDeferredRelease()
        {
            if (copies.Count == 0 || nativeDispatchDepth != 0) return;
            InputSystem.onBeforeUpdate -= BeginUpdate;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall -= FinishDeferredRelease;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= FinishDeferredRelease;
            UnityEditor.EditorApplication.quitting -= FinishDeferredRelease;
#endif
            foreach (var copy in copies.Values)
            {
                copy.Disable();
                if (Application.isPlaying) Object.Destroy(copy);
                else Object.DestroyImmediate(copy);
            }
            copies.Clear();
        }
    }
}
