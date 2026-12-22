using System;
using System.Reflection;
using UnityEngine;

namespace ValheimFurryProject;

/// <summary>
/// Runs the purchased solver's normal lifecycle after this host's skeleton sync.
/// The component stays disabled so Unity cannot also run it, or run its LateUpdate
/// before our parallel skeleton is posed. No particle integration is implemented here.
/// </summary>
internal sealed class DynamicBoneChain
{
    private static readonly Action<DynamicBone> UpdateSolver = Message("Update");
    private static readonly Action<DynamicBone> LateUpdateSolver = Message("LateUpdate");
    private static readonly Action<DynamicBone> RestoreTransforms = Message("OnDisable");
    private static readonly Action<DynamicBone> ResetPositions = Message("OnEnable");

    internal DynamicBone Solver { get; }
    private bool _needsReset = true;
    private int _lastFrame = -1;

    internal DynamicBoneChain(DynamicBone solver)
    {
        Solver = solver;
        solver.enabled = false;
        // Batched workers would allow one host to simulate another before its sync.
        solver.m_Multithread = false;
        solver.SetupParticles();
    }

    internal void Suspend()
    {
        if (Solver == null) return;
        // Unity may destroy child bones before the bundle's lifetime callback.
        // In that case the vendor restore cannot traverse its particle tree.
        try { RestoreTransforms(Solver); }
        catch (MissingReferenceException) { }
        _needsReset = true;
    }

    internal void Tick()
    {
        if (Solver == null || Solver.m_Root == null) return;
        if (!Solver.gameObject.activeInHierarchy || Time.deltaTime <= 0f)
        {
            Suspend();
            return;
        }
        if (_lastFrame == Time.frameCount) return;
        _lastFrame = Time.frameCount;

        // Update restores authored local transforms, just as it does before an
        // Animator in stock Dynamic Bone. Our tail/ear bones have no animator.
        UpdateSolver(Solver);
        if (_needsReset)
        {
            // Bind happens in the authored pose. Seed particles only after the
            // first live/corpse pose, or after reactivation, to avoid a launch impulse.
            ResetPositions(Solver);
            _needsReset = false;
        }
        LateUpdateSolver(Solver);
    }

    internal void Release()
    {
        if (Solver == null) return;
        RestoreTransforms(Solver);
        BeastBodyRig.DestroyOwnedObject(Solver);
    }

    private static Action<DynamicBone> Message(string name)
    {
        var method = typeof(DynamicBone).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic,
            null, Type.EmptyTypes, null) ?? throw new MissingMethodException(typeof(DynamicBone).FullName, name);
        return (Action<DynamicBone>)Delegate.CreateDelegate(typeof(Action<DynamicBone>), method);
    }
}
