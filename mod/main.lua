-- Kannagi Usagi (UE 5.1): local Reimu model replacement.
-- F6 enables Reimu; F9 restores the original character.
local base='__MOD_DIRECTORY__/'
local attachments=dofile(base..'Scripts/attachments.lua')
local enabled=true
local asset,template,loader,current,failedPawn
local busy=false
local function valid(o) return o and o:IsValid() end
local function log(s) print('[ReimuSwap] '..s..'\n') end
local function restore()
 if current then
  attachments.restore(current)
  if valid(current.source) then
   current.source:SetVisibility(current.visible,false)
   current.source.VisibilityBasedAnimTickOption=current.tick
  end
  if valid(current.display) then current.display:K2_DestroyComponent(current.pawn) end
 end
 current=nil
end
local function loadModel(pawn)
 if valid(asset) then return end
 local outer
 ForEachUObject(function(o) if o:GetFullName()=='Package /Engine/Transient' then outer=o end end)
 assert(valid(outer),'Transient package unavailable')
 template=StaticConstructObject(StaticFindObject('/Script/VRM4U.VrmAssetListObject'),outer,FName('ReimuSwapTemplate'),0x80)
 template.bAssetSave=false;template.bSkipMorphTarget=false
 local sets={MtoonLitSet='DS_VRMMToonLit',MtoonUnlitSet='DS_VRMMToonUnLit',SSSSet='DS_VRMSSS',SSSProfileSet='DS_VRMSSSProfile',UnlitSet='DS_VRMUnlit',GLTFSet='DS_VRMGLTF',CustomSet='DS_VRMCustom'}
 for k,v in pairs(sets) do
  local obj=LoadAsset('/VRM4U/ImportDataSet/'..v..'.'..v)
  assert(valid(obj),'Missing material set: '..v);template[k]=obj
 end
 loader=StaticConstructObject(StaticFindObject('/Script/VRM4ULoader.VrmLoaderComponent'),outer,FName('ReimuSwapLoader'),0x80)
 loader:LoadVRMFileAsync(template,base..'Model/reimu_full.vrm')
 asset=loader.AssetList
 assert(valid(asset) and valid(asset.SkeletalMesh) and asset.Materials:GetArrayNum()>0,'Model import failed')
 log('Model and materials loaded')
end
local function apply(pawn)
 local mesh=pawn.Mesh
 if not valid(mesh) or not valid(mesh.SkeletalMesh) then return end
 loadModel(pawn)
 restore()
 local d=StaticConstructObject(StaticFindObject('/Script/Engine.SkeletalMeshComponent'),pawn,FName('ReimuSwapDisplay'),0)
 current={pawn=pawn,source=mesh,display=d,visible=mesh:IsVisible(),tick=mesh.VisibilityBasedAnimTickOption}
 d:SetSkeletalMeshAsset(asset.SkeletalMesh)
 pawn:FinishAddComponent(d,true,{Rotation={X=0,Y=0,Z=0,W=1},Translation={X=0,Y=0,Z=0},Scale3D={X=1,Y=1,Z=1}})
 d:K2_AttachToComponent(mesh,FName('None'),2,2,2,false)
 d:SetRelativeScale3D({X=1,Y=1,Z=1})
 d:SetCollisionEnabled(0)
 mesh.VisibilityBasedAnimTickOption=0
 d:SetAnimClass(StaticFindObject('/Script/VRM4U.VrmAnimInstanceCopy'))
 local anim=d:GetAnimInstance()
 assert(valid(anim),'Animation initialization failed')
 anim:SetSkeletalMeshCopyData(asset,mesh,mesh,asset,asset.VrmMetaObject)
 anim:SetVrmSpringBoneBool(false,true,false,true)
 anim:SetVrmSpringBoneParam(1,{X=0,Y=0,Z=0},4,0,0)
 d:AddTickPrerequisiteComponent(mesh)
 mesh:SetVisibility(false,false)
 attachments.apply(current)
 log('Applied to '..pawn:GetFullName())
end
local function update()
 if not enabled then return end
 local pc=FindFirstOf('PlayerController')
 if not valid(pc) then return end
 local pawn=pc.Pawn
 if not valid(pawn) or not pawn:GetFullName():find('Player_BP_C') then return end
 if current and valid(current.pawn) and current.pawn:GetAddress()==pawn:GetAddress() and valid(current.display) then attachments.update(current);return end
 if failedPawn==pawn:GetAddress() then return end
 local ok,err=pcall(apply,pawn)
 if not ok then
  failedPawn=pawn:GetAddress()
  pcall(restore)
  log('Replacement failed; original retained. '..tostring(err))
 end
end
RegisterKeyBind(Key.F6,function() ExecuteInGameThread(function() enabled=true;failedPawn=nil;update() end) end)
RegisterKeyBind(Key.F9,function() ExecuteInGameThread(function() enabled=false;restore();log('Original restored') end) end)
LoopAsync(750,function()
 if not busy then
  busy=true
  ExecuteInGameThread(function() local ok,err=pcall(update);busy=false;if not ok then log(tostring(err)) end end)
 end
 return false
end)
log('Enabled. F6: Reimu; F9: original')
