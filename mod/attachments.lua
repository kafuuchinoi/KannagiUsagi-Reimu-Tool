-- Recreate the original attachment sockets on the replacement skeleton.
local M={}
local HIDE_SHEATH=__HIDE_SHEATH__
local function vec(v) return {X=v.X,Y=v.Y,Z=v.Z} end
local function valid(o) return o and o:IsValid() end
function M.apply(c)
 c.anchors={};c.attachments={};c.hiddenAccessories={}
 local mathlib=StaticFindObject('/Script/Engine.Default__KismetMathLibrary')
 local seen={}
 for _,ar in ipairs({c.source.SkeletalMesh.Sockets,c.source.SkeletalMesh.Skeleton.Sockets}) do
  ar:ForEach(function(_,v)
   local s=v:get();local n=s.SocketName:ToString()
   if not seen[n] and c.display:GetBoneIndex(s.BoneName)>=0 then
    seen[n]=true
    local a=StaticConstructObject(StaticFindObject('/Script/Engine.SceneComponent'),c.pawn,FName('ReimuAnchor_'..n),0)
    local r=s.RelativeRotation
    local q=mathlib:Conv_RotatorToQuaternion({Pitch=r.Pitch,Yaw=r.Yaw,Roll=r.Roll})
    c.pawn:FinishAddComponent(a,true,{Rotation={X=q.X,Y=q.Y,Z=q.Z,W=q.W},Translation=vec(s.RelativeLocation),Scale3D=vec(s.RelativeScale)})
    a:K2_AttachToComponent(c.display,s.BoneName,0,0,0,false)
    a.RelativeLocation=vec(s.RelativeLocation)
    a.RelativeRotation={Pitch=r.Pitch,Yaw=r.Yaw,Roll=r.Roll}
    a:SetRelativeScale3D(vec(s.RelativeScale))
    c.anchors[n]=a
   end
  end)
 end
 M.update(c)
end
function M.update(c)
 for _,o in ipairs(FindAllOf('SceneComponent') or {}) do
  if valid(o) then
   if HIDE_SHEATH and o:GetFullName():match('%.katana2_katana2_sheath$') then
    local owner=o:GetOwner()
    if valid(owner) and owner:GetAddress()==c.pawn:GetAddress() then
     c.hiddenAccessories=c.hiddenAccessories or {}
     local key=o:GetAddress()
     if not c.hiddenAccessories[key] then
      c.hiddenAccessories[key]={component=o,visible=o:IsVisible(),hidden=o.bHiddenInGame}
     end
     o:SetVisibility(false,false)
     o:SetHiddenInGame(true,false)
    end
   end
   local p=o:GetAttachParent()
   if valid(p) and p:GetAddress()==c.source:GetAddress() then
    local socket=o:GetAttachSocketName();local anchor=c.anchors[socket:ToString()]
    if valid(anchor) then
     local key=o:GetAddress()
     if not c.attachments[key] then c.attachments[key]={component=o,socket=socket} end
     o:K2_AttachToComponent(anchor,FName('None'),0,0,0,false)
    end
   end
  end
 end
end
function M.restore(c)
 for _,v in pairs(c.hiddenAccessories or {}) do
  if valid(v.component) then
   v.component:SetHiddenInGame(v.hidden or false,false)
   v.component:SetVisibility(v.visible,false)
  end
 end
 for _,v in pairs(c.attachments or {}) do
  if valid(v.component) and valid(c.source) then v.component:K2_AttachToComponent(c.source,v.socket,0,0,0,false) end
 end
 for _,a in pairs(c.anchors or {}) do if valid(a) then a:K2_DestroyComponent(c.pawn) end end
end
return M
