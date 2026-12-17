using Sandbox;
using Sandbox.Mounting;
using Sandbox.Npcs.Layers;
using System;
using System.Globalization;

namespace SourceEngine2.Deadlock;

sealed class PrefabSpec
{
	public string File;
	public string ModelPath;
	public string Tag;
	public string Title;
	public string Kind;
	public string ScriptKey = "";
	public string ScriptTitle = "";
	public string ScriptStats = "{}";
	public string ScriptBehaviour = "{}";
	public string ScriptMatch = "";
	public string WeaponSet = "";
	public string WeaponStats = "{}";
	public string WeaponBehaviour = "{}";
	public string HeroKey = "";
	public int HeroId;
	public string GunModel = "";
	public string GunAttachment = "";
	public bool GunEmbedded;
	public string BotDifficulty = "";
	public string Team = "Enemy";
	public float MaxHealth;
	public float SightRange;
	public float HearingRange;
	public float FieldOfView = 200f;
	public float MoveSpeed;
}

/// <summary>Builds one spawnable prefab from a Deadlock model and its script data.</summary>
sealed class PrefabLoader( GameMount mount, PrefabSpec spec ) : ResourceLoader
{
	PrefabFile prefab;

	protected override object Load()
	{
		var modelPath = $"mount://{mount.Ident}/{spec.ModelPath}";
		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", spec.Title )
			.WithMetadata( "Group", mount.Title )
			.WithMetadata( "PreviewModel", modelPath )
			.WithMetadata( "SourceModel", spec.ModelPath )
			.WithMetadata( "ScriptKind", spec.Kind )
			.WithMetadata( "ScriptKey", spec.ScriptKey )
			.WithMetadata( "ScriptTitle", spec.ScriptTitle )
			.WithMetadata( "ScriptStats", spec.ScriptStats )
			.WithMetadata( "ScriptBehaviour", spec.ScriptBehaviour )
			.WithMetadata( "ScriptMatch", spec.ScriptMatch )
			.WithMetadata( "WeaponSet", spec.WeaponSet )
			.WithMetadata( "WeaponStats", spec.WeaponStats )
			.WithMetadata( "WeaponBehaviour", spec.WeaponBehaviour )
			.WithMetadata( "HeroKey", spec.HeroKey )
			.WithMetadata( "HeroId", spec.HeroId.ToString( CultureInfo.InvariantCulture ) )
			.WithMetadata( "GunModel", spec.GunModel )
			.WithMetadata( "GunAttachment", spec.GunAttachment )
			.WithMetadata( "GunEmbedded", spec.GunEmbedded ? "true" : "false" )
			.WithMetadata( "BotDifficulty", spec.BotDifficulty )
			.WithMetadata( "Team", spec.Team );

		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, spec.Title ) { NetworkMode = NetworkMode.Object };
			root.Tags.Add( spec.Tag, "removable" );

			var isNpc = spec.Kind is "npc" or "npc_model" or "hero_bot";
			if ( isNpc )
			{
				var renderer = root.AddComponent<SkinnedModelRenderer>();
				renderer.Model = Model.Load( modelPath );
				root.AddComponent<ModelHitboxes>().Renderer = renderer;

				var info = root.AddComponent<DeadlockScriptInfo>();
				FillInfo( info, spec );

				var senses = root.AddComponent<SensesLayer>();
				senses.SightRange = spec.SightRange > 0 ? spec.SightRange : 1600f;
				senses.HearingRange = spec.HearingRange > 0 ? spec.HearingRange : 1100f;
				senses.FieldOfView = spec.FieldOfView > 0 ? spec.FieldOfView : 200f;

				var agent = root.AddComponent<NavMeshAgent>();
				agent.MaxSpeed = spec.MoveSpeed > 0 ? spec.MoveSpeed : 248f;
				agent.Radius = 16f;
				agent.Height = 72f;
				root.AddComponent<NavigationLayer>();
				root.AddComponent<SpeechLayer>();
				root.AddComponent<Rigidbody>();

				var collider = root.AddComponent<BoxCollider>();
				if ( renderer.Model is not null && !renderer.Model.IsError )
				{
					collider.Center = renderer.Model.Bounds.Center;
					collider.Scale = renderer.Model.Bounds.Size;
				}

				var npc = root.AddComponent<DeadlockNpc>();
				npc.ScriptKey = spec.ScriptKey;
				npc.ScriptTitle = spec.ScriptTitle;
				npc.ScriptKind = spec.Kind;
				npc.Team = string.IsNullOrEmpty( spec.Team ) ? "Enemy" : spec.Team;
				npc.DisplayTitle = spec.Title;
				npc.ScriptMaxHealth = spec.MaxHealth;
				npc.ScriptSightRange = spec.SightRange;
				npc.ScriptHearingRange = spec.HearingRange;
				npc.ScriptFieldOfView = spec.FieldOfView > 0 ? spec.FieldOfView : 200f;
				npc.ScriptMoveSpeed = spec.MoveSpeed;
				npc.HeroKey = spec.HeroKey;
				npc.WeaponSet = spec.WeaponSet;
				npc.BotDifficulty = spec.BotDifficulty;
				npc.ScriptStats = spec.ScriptStats;
				npc.ScriptBehaviour = spec.ScriptBehaviour;
				npc.WeaponStats = spec.WeaponStats;
				npc.GunModel = spec.GunModel;
				npc.GunAttachment = spec.GunAttachment;
				npc.GunEmbedded = spec.GunEmbedded;

				if ( spec.Kind == "hero_bot" )
				{
					var attachment = root.AddComponent<DeadlockHeroGunAttachment>();
					attachment.EmbeddedGun = spec.GunEmbedded;
					attachment.GunModel = spec.GunModel;
					attachment.AttachmentHint = string.IsNullOrEmpty( spec.GunAttachment ) ? "weapon_attach" : spec.GunAttachment;

					if ( !spec.GunEmbedded && !string.IsNullOrEmpty( spec.GunModel ) )
					{
						var gun = new GameObject( true, "gun" ) { NetworkMode = NetworkMode.Object };
						gun.Tags.Add( "weapon", "removable" );
						gun.SetParent( root, false );
						gun.AddComponent<ModelRenderer>().Model = Model.Load( $"mount://{mount.Ident}/{spec.GunModel}" );
					}
				}
			}
			else
			{
				var renderer = root.AddComponent<ModelRenderer>();
				renderer.Model = Model.Load( modelPath );
				var info = root.AddComponent<DeadlockScriptInfo>();
				FillInfo( info, spec );
			}
		}

		return prefab = builder.Create();
	}

	static void FillInfo( DeadlockScriptInfo info, PrefabSpec spec )
	{
		info.Kind = spec.Kind;
		info.ScriptKey = spec.ScriptKey;
		info.ScriptTitle = spec.ScriptTitle;
		info.SourceModel = spec.ModelPath;
		info.ScriptStats = spec.ScriptStats;
		info.ScriptBehaviour = spec.ScriptBehaviour;
		info.ScriptMatch = spec.ScriptMatch;
		info.WeaponSet = spec.WeaponSet;
		info.WeaponStats = spec.WeaponStats;
		info.WeaponBehaviour = spec.WeaponBehaviour;
		info.HeroKey = spec.HeroKey;
		info.HeroId = spec.HeroId;
		info.GunModel = spec.GunModel;
		info.GunAttachment = spec.GunAttachment;
		info.GunEmbedded = spec.GunEmbedded;
		info.BotDifficulty = spec.BotDifficulty;
	}

	protected override void Shutdown()
	{
		if ( prefab is not null ) PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}
}
