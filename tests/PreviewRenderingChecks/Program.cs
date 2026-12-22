using System;
using ValheimFurryProject;
using UnityEngine;

int checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    checks++;
}
bool Near(Vector3 a, Vector3 b) => (a - b).Magnitude < .0001f;

var male = new Mesh();
var female = new Mesh();
var blank = new Mesh();
var vis = new VisEquipment { m_bodyModel = new SkinnedMeshRenderer { sharedMesh = male },
    m_models = new[] { new VisEquipment.Model { m_mesh = male }, new VisEquipment.Model { m_mesh = female } } };
BeastBodyPatch.SetEmptyMesh(blank);
Check(BeastBodyPatch.GetHumanBodySourceMesh(vis) == male, "Initial Viking must retain its real body mesh.");
BeastBodyPatch.HideBody(vis);
Check(vis.m_bodyModel.sharedMesh == blank, "Active fox did not hide its Viking mesh.");
Check(BeastBodyPatch.GetHumanBodySourceMesh(vis) == male, "Blanked male preview lost its bind-pose source.");
vis.ModelIndex = 1;
Check(BeastBodyPatch.GetHumanBodySourceMesh(vis) == female, "Gender change used the previous body's bind poses.");
BeastBodyPatch.RestoreBody(vis);
Check(vis.m_bodyModel.sharedMesh == female, "Returning to Viking did not restore the selected body type.");
var replacement = new Mesh();
vis.m_bodyModel.sharedMesh = replacement;
Check(BeastBodyPatch.GetHumanBodySourceMesh(vis) == replacement, "An unblanked third-party body mesh was ignored.");
for (int i = 0; i < 6; i++)
{
    vis.ModelIndex = i % 2;
    BeastBodyPatch.HideBody(vis);
    BeastBodyPatch.HideBody(vis);
    Check(vis.m_bodyModel.sharedMesh == blank, "Repeated camera callbacks failed to hide the body.");
    Check(BeastBodyPatch.GetHumanBodySourceMesh(vis) == (i % 2 == 0 ? male : female), "Repeated race/body switches retained stale source mesh.");
    BeastBodyPatch.RestoreBody(vis);
    Check(vis.m_bodyModel.sharedMesh != blank, "Viking remained blank after repeated switches.");
}

vis.m_models = null;
vis.m_bodyModel.sharedMesh = replacement;
BeastBodyPatch.HideBody(vis);
BeastBodyPatch.HideBody(vis);
Check(BeastBodyPatch.GetHumanBodySourceMesh(vis) == replacement, "Repeated camera callbacks lost the original mesh.");
BeastBodyPatch.RestoreBody(vis);
Check(vis.m_bodyModel.sharedMesh == replacement, "Missing model table prevented restoration.");

var host = new Humanoid();
var head = new GameObject("Head").transform;
head.localPosition = new Vector3(2, 3, 4);
head.localScale = new Vector3(95, 95, 95);
var beast = new GameObject("Head_1").transform;
beast.localPosition = new Vector3(2.1f, 3.1f, 4.1f);
beast.localScale = new Vector3(100, 100, 100);
BeastBodyPatch.Targets[(host, head)] = beast;
var offset = new Vector3(.001f, -.002f, .003f);
var proxy = HairAndHelmetFix.Proxy(host, head, beast, "hair", offset);
Check(proxy.parent == head, "Proxy is owned by a disposable beast skeleton.");
Check(Near(proxy.position, beast.TransformPoint(offset)), "Slider offset did not reach the hair proxy.");
Check(Near(proxy.lossyScale, beast.lossyScale), "Hair proxy scale differs from the rendered head.");
beast.localPosition = new Vector3(3, 4, 5);
beast.localRotation = new Quaternion(0, 0, .70710677f, .70710677f);
HairAndHelmetFix.SyncHostAttachments(host);
Check(Near(proxy.position, beast.TransformPoint(offset)), "Hair did not follow idle translation/rotation in the same frame.");
var rebuilt = new GameObject("ReplacementHead").transform;
rebuilt.localPosition = new Vector3(4, 5, 6);
rebuilt.localScale = beast.localScale;
BeastBodyPatch.Targets[(host, head)] = rebuilt;
HairAndHelmetFix.SyncHostAttachments(host);
Check(proxy.parent == head && Near(proxy.position, rebuilt.TransformPoint(offset)), "Race change left hair following the old skeleton.");
Check(HairAndHelmetFix.Proxy(host, head, rebuilt, "hair", default) == proxy, "Race change needlessly replaced the persistent hair bone.");
Check(Near(proxy.position, rebuilt.position), "Reset/zero slider value did not move the existing proxy.");

var other = new Humanoid();
var otherHead = new GameObject("OtherHead").transform;
var otherTarget = new GameObject("OtherBeastHead").transform;
BeastBodyPatch.Targets[(other, otherHead)] = otherTarget;
var otherProxy = HairAndHelmetFix.Proxy(other, otherHead, otherTarget, "hair", offset);
Vector3 otherPosition = otherProxy.position;
otherTarget.localPosition = new Vector3(10, 10, 10);
HairAndHelmetFix.SyncHostAttachments(host);
Check(Near(otherProxy.position, otherPosition), "One preview updated another host's hair.");

var joint = new GameObject("Helmet_attach").transform;
joint.SetParent(head, false);
joint.localPosition = new Vector3(0, .01f, 0);
var item = new GameObject("attach").transform;
item.SetParent(joint, false);
item.localPosition = new Vector3(.001f, 0, 0);
Vector3 originalLocal = item.localPosition;
Vector3 headLocal = head.InverseTransformPoint(joint.TransformPoint(originalLocal));
HairAndHelmetFix.Rigid(host, item, offset);
Check(Near(item.position, rebuilt.TransformPoint(headLocal + offset)), "Rigid hair remained on the invisible Viking head.");
Vector3 firstApplied = item.position;
for (int i = 0; i < 20; i++) HairAndHelmetFix.Rigid(host, item, offset);
Check(Near(item.position, firstApplied), "Repeated rigid updates accumulated offsets.");
rebuilt.localPosition += new Vector3(.5f, 0, 0);
HairAndHelmetFix.SyncHostAttachments(host);
Check(Near(item.position, rebuilt.TransformPoint(headLocal + offset)), "Rigid attachment did not follow idle motion.");
BeastBodyPatch.Targets.Remove((host, head));
HairAndHelmetFix.Proxy(host, head, head, "hair", default);
HairAndHelmetFix.Rigid(host, item, default);
Check(Near(item.localPosition, originalLocal), "Returning to the original head retained the beast displacement.");
Console.WriteLine($"Passed {checks} preview mesh and attachment regression checks (game boundary doubles; no Unity rendering).");
