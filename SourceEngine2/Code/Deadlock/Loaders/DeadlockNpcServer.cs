using Sandbox;
using Sandbox.Npcs;
using Sandbox.Npcs.Layers;
using System;
using System.Linq;

namespace SourceEngine2.Deadlock;

/// <summary>Real Deadlock script data carried by a mounted prefab and its spawned components.</summary>
public sealed class DeadlockScriptInfo : Component
{
	[Property] public string Kind { get; set; } = "";
	[Property] public string ScriptKey { get; set; } = "";
	[Property] public string ScriptTitle { get; set; } = "";
	[Property] public string SourceModel { get; set; } = "";
	[Property] public string ScriptStats { get; set; } = "";
	[Property] public string ScriptBehaviour { get; set; } = "";
	[Property] public string WeaponSet { get; set; } = "";
	[Property] public string WeaponStats { get; set; } = "";
	[Property] public string WeaponBehaviour { get; set; } = "";
	[Property] public string HeroKey { get; set; } = "";
	[Property] public int HeroId { get; set; }
	[Property] public string GunModel { get; set; } = "";
	[Property] public string GunAttachment { get; set; } = "";
	[Property] public bool GunEmbedded { get; set; }
	[Property] public string BotDifficulty { get; set; } = "";
	[Property] public string ScriptMatch { get; set; } = "";

	public string Stat( string key ) => ScriptJson.Get( ScriptStats, key );
	public string WeaponStat( string key ) => ScriptJson.Get( WeaponStats, key );
	public string Behaviour( string key ) => ScriptJson.Get( ScriptBehaviour, key );
}

/// <summary>
/// Deadlock NPC brain using the engine combat NPC scheduler. Its stats and team come from
/// the Deadlock script database through <see cref="DeadlockNpcServerLoader"/>.
/// </summary>
public sealed class DeadlockNpc : BaseCombatNpc
{
	[Property] public string ScriptKey { get; set; } = "";
	[Property] public string ScriptTitle { get; set; } = "";
	[Property] public string ScriptKind { get; set; } = "";
	[Property] public string Team { get; set; } = "Enemy";
	[Property] public string DisplayTitle { get; set; } = "";
	[Property] public float ScriptMaxHealth { get; set; }
	[Property] public float ScriptSightRange { get; set; }
	[Property] public float ScriptHearingRange { get; set; }
	[Property] public float ScriptFieldOfView { get; set; } = 200f;
	[Property] public float ScriptMoveSpeed { get; set; }
	[Property] public string HeroKey { get; set; } = "";
	[Property] public string WeaponSet { get; set; } = "";
	[Property] public string BotDifficulty { get; set; } = "";
	[Property] public string ScriptStats { get; set; } = "";
	[Property] public string ScriptBehaviour { get; set; } = "";
	[Property] public string WeaponStats { get; set; } = "";
	[Property] public string GunModel { get; set; } = "";
	[Property] public string GunAttachment { get; set; } = "";
	[Property] public bool GunEmbedded { get; set; }

	public bool LoadedFromScript { get; internal set; }
	public string LoadedBy { get; internal set; } = "";
	public float AppliedMaxHealth { get; internal set; }
	public float AppliedSightRange { get; internal set; }
	public float AppliedMoveSpeed { get; internal set; }

	public override string Faction => Team.ToLowerInvariant() switch
	{
		"ally" => Factions.Ally,
		"neutral" => Factions.Citizen,
		_ => Factions.Enemy
	};

	protected override void SetupRelationships()
	{
		base.SetupRelationships();
		if ( Team.Equals( "Ally", StringComparison.OrdinalIgnoreCase ) )
		{
			SetRelationship( Factions.Enemy, Disposition.Hostile );
			SetRelationship( Factions.Monster, Disposition.Hostile );
		}
		else if ( Team.Equals( "Neutral", StringComparison.OrdinalIgnoreCase ) )
		{
			SetRelationship( Factions.Enemy, Disposition.Hostile );
			SetRelationship( Factions.Monster, Disposition.Hostile );
			SetRelationship( Factions.Ally, Disposition.Fearful );
		}
		else
		{
			SetRelationship( Factions.Ally, Disposition.Hostile );
			SetRelationship( Factions.Player, Disposition.Hostile );
			SetRelationship( Factions.Citizen, Disposition.Hostile );
		}
	}

	protected override void OnStart()
	{
		try { base.OnStart(); }
		finally { DeadlockNpcServerLoader.Load( this ); }
	}
}

/// <summary>
/// Deadlock server loader for NPC AI. Applies the script-backed health, senses, movement and
/// team values to the engine combat NPC when the server starts it.
/// </summary>
public static class DeadlockNpcServerLoader
{
	public static void Load( DeadlockNpc npc )
	{
		if ( npc is null || npc.LoadedFromScript ) return;
		if ( npc.Renderer is null ) npc.Renderer = npc.GetComponent<SkinnedModelRenderer>();
		if ( !string.IsNullOrEmpty( npc.DisplayTitle ) ) npc.DisplayName = npc.DisplayTitle;

		var health = npc.ScriptMaxHealth > 0 ? npc.ScriptMaxHealth : npc.Health;
		if ( health > 0 )
		{
			npc.Health = health;
			npc.AppliedMaxHealth = health;
		}

		var senses = npc.GetComponent<SensesLayer>();
		if ( senses is not null )
		{
			if ( npc.ScriptSightRange > 0 ) senses.SightRange = npc.ScriptSightRange;
			if ( npc.ScriptHearingRange > 0 ) senses.HearingRange = npc.ScriptHearingRange;
			if ( npc.ScriptFieldOfView > 0 ) senses.FieldOfView = npc.ScriptFieldOfView;
			npc.AppliedSightRange = senses.SightRange;
		}

		var agent = npc.GetComponent<NavMeshAgent>();
		if ( agent is not null && npc.ScriptMoveSpeed > 0 )
		{
			agent.MaxSpeed = npc.ScriptMoveSpeed;
			npc.AppliedMoveSpeed = agent.MaxSpeed;
		}
		var navigation = npc.GetComponent<NavigationLayer>();
		if ( navigation is not null && npc.ScriptMoveSpeed > 0 )
		{
			navigation.RunSpeed = npc.ScriptMoveSpeed;
			navigation.WalkSpeed = npc.ScriptMoveSpeed * 0.5f;
		}

		npc.LoadedFromScript = true;
		npc.LoadedBy = "DeadlockNpcServerLoader";
	}
}

/// <summary>
/// Keeps a hero's gun attached to the hero model's weapon bone/attachment. Hero models
/// whose gun is embedded select the gun bodygroup when present; standalone hero gun
/// models are positioned at the weapon bone on spawn and every frame.
/// </summary>
public sealed class DeadlockHeroGunAttachment : Component
{
	[Property] public string AttachmentHint { get; set; } = "weapon_attach";
	[Property] public string BoneCandidates { get; set; } = "weapon_hand_R,weaponHand_R,weapon_bone_R,weapon_bone,weapon,weaponPivot,weapon_attach";
	[Property] public bool EmbeddedGun { get; set; }
	[Property] public string GunModel { get; set; } = "";

	public string ResolvedBone { get; private set; } = "";
	public string ResolvedMode { get; private set; } = "";
	public bool HasAttachmentPoint { get; private set; }
	public bool GunAttached { get; private set; }
	public bool BodyGroupApplied { get; private set; }
	public Vector3 GunWorldPosition { get; private set; }
	public Rotation GunWorldRotation { get; private set; } = Rotation.Identity;

	SkinnedModelRenderer heroRenderer;
	GameObject gunObject;
	bool attached;

	protected override void OnStart()
	{
		base.OnStart();
		Attach();
	}

	protected override void OnUpdate()
	{
		if ( heroRenderer?.Model is null || heroRenderer.Model.IsError ) return;
		if ( !attached )
		{
			if ( ResolvedMode == "bone" && gunObject is not null )
			{
				TryAttachGunToBone();
				return;
			}
			if ( ResolvedMode is "embedded-mesh" or "embedded-bodygroup" )
			{
				if ( string.IsNullOrEmpty( ResolvedBone ) ) ResolveBonePosition();
				if ( string.IsNullOrEmpty( ResolvedBone ) ) return;
				if ( heroRenderer.TryGetBoneTransform( ResolvedBone, out var pendingBone ) )
				{
					GunWorldPosition = pendingBone.Position;
					GunWorldRotation = pendingBone.Rotation;
					attached = true;
				}
			}
			return;
		}
		if ( string.IsNullOrEmpty( ResolvedBone ) ) ResolveBonePosition();
		if ( string.IsNullOrEmpty( ResolvedBone ) ) return;
		if ( !heroRenderer.TryGetBoneTransform( ResolvedBone, out var boneTransform ) ) return;
		if ( ResolvedMode == "bone" && gunObject is not null )
		{
			ApplyGunTransform( boneTransform );
		}
		else
		{
			GunWorldPosition = boneTransform.Position;
			GunWorldRotation = boneTransform.Rotation;
		}
	}

	void Attach()
	{
		heroRenderer ??= GetComponent<SkinnedModelRenderer>();
		if ( heroRenderer?.Model is null || heroRenderer.Model.IsError ) return;

		if ( !string.IsNullOrEmpty( AttachmentHint ) )
		{
			try
			{
				var attachment = heroRenderer.Model.GetAttachment( AttachmentHint );
				if ( attachment is not null ) HasAttachmentPoint = true;
			}
			catch ( Exception ) { }
		}

		var appliedBodyGroup = TryApplyGunBodyGroup();
		if ( appliedBodyGroup )
		{
			BodyGroupApplied = true;
			ResolvedMode = "embedded-bodygroup";
			GunAttached = true;
			attached = true;
			var child = FindGunObject();
			if ( child is not null ) child.Enabled = false;
			ResolveBonePosition();
			return;
		}

		if ( EmbeddedGun )
		{
			ResolvedMode = "embedded-mesh";
			GunAttached = true;
			attached = true;
			ResolveBonePosition();
			return;
		}

		gunObject ??= FindGunObject();
		if ( gunObject is null ) return;
		gunObject.Enabled = true;
		ResolvedMode = "bone";
		TryAttachGunToBone();
	}

	void TryAttachGunToBone()
	{
		if ( heroRenderer?.Model is null || gunObject is null ) return;
		foreach ( var candidate in BoneCandidates.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) )
		{
			if ( !heroRenderer.TryGetBoneTransform( candidate, out var boneTransform ) ) continue;
			ResolvedBone = candidate;
			ApplyGunTransform( boneTransform );
			GunAttached = true;
			attached = true;
			return;
		}
	}

	bool TryApplyGunBodyGroup()
	{
		if ( heroRenderer?.Model is null ) return false;
		var part = heroRenderer.Model.Parts.Get( "gun" );
		if ( part is null || part.Choices.Count == 0 ) return false;
		heroRenderer.SetBodyGroup( part.Index, 0 );
		return true;
	}

	GameObject FindGunObject()
	{
		foreach ( var childRenderer in GameObject.GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( childRenderer.GameObject == GameObject ) continue;
			return childRenderer.GameObject;
		}
		return null;
	}

	void ResolveBonePosition()
	{
		foreach ( var candidate in BoneCandidates.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) )
		{
			if ( !heroRenderer.TryGetBoneTransform( candidate, out var boneTransform ) ) continue;
			ResolvedBone = candidate;
			GunWorldPosition = boneTransform.Position;
			GunWorldRotation = boneTransform.Rotation;
			return;
		}
	}

	void ApplyGunTransform( Transform boneTransform )
	{
		if ( gunObject is null ) return;
		gunObject.WorldPosition = boneTransform.Position;
		gunObject.WorldRotation = boneTransform.Rotation;
		GunWorldPosition = gunObject.WorldPosition;
		GunWorldRotation = gunObject.WorldRotation;
	}
}
