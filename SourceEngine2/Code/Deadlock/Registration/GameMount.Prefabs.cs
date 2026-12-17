using Sandbox;
using Sandbox.Mounting;
using SourceEngine2.Base;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SourceEngine2.Deadlock;

sealed partial class GameMount
{
	static readonly string[] WeaponNameParts = ["_gun", "_sword", "_crossbow", "weapon_"];
	static readonly string[] IgnoredNameParts = ["gibs", "lowres", "wood_plank", "zipline_container", "cracked_soul", "piece_", "particle"];

	internal DeadlockScriptDatabase Scripts { get; private set; }

	internal override void RegisterPrefabs( MountContext context, Content content )
	{
		Scripts = DeadlockScriptDatabase.Load( content );
		foreach ( var hero in Scripts.Heroes.Values )
		{
			if ( string.IsNullOrEmpty( hero.Model ) || !content.Contains( hero.Model + "_c" ) ) continue;
			ResolveHeroGun( content, hero );
		}

		var registered = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var file in content.FindFiles( "models/", ".vmdl_c" ) )
		{
			if ( !TryClassify( file, out var prefabPath, out var tag ) || !registered.Add( prefabPath ) ) continue;
			var spec = BuildModelSpec( file, tag );
			var loader = new PrefabLoader( this, spec );
			loader.Tags.Add( tag );
			context.Add( ResourceType.PrefabFile, prefabPath, loader );
		}

		// Real heroes from heroes.vdata become spawnable NPC bot prefabs with their models and guns.
		var heroCount = 0;
		foreach ( var hero in Scripts.Heroes.Values.OrderBy( h => h.ShortKey, StringComparer.OrdinalIgnoreCase ) )
		{
			if ( string.IsNullOrEmpty( hero.Model ) || !content.Contains( hero.Model + "_c" ) ) continue;
			var prefabPath = $"entities/npcs/heroes/{hero.ShortKey.ToLowerInvariant()}.prefab";
			if ( !registered.Add( prefabPath ) ) continue;
			var spec = BuildHeroSpec( hero );
			var loader = new PrefabLoader( this, spec );
			loader.Tags.Add( "npc" );
			context.Add( ResourceType.PrefabFile, prefabPath, loader );
			heroCount++;
		}

		// Real item/upgrade definitions from abilities.vdata become Entities entries with their script stats.
		var previewItemModel = ResolveItemPreviewModel( content );
		var itemCount = 0;
		if ( !string.IsNullOrEmpty( previewItemModel ) )
		{
			foreach ( var block in Scripts.ItemDefinitions().OrderBy( b => b.Key, StringComparer.OrdinalIgnoreCase ) )
			{
				var prefabPath = $"entities/items/script/{block.Key.ToLowerInvariant()}.prefab";
				if ( !registered.Add( prefabPath ) ) continue;
				var spec = new PrefabSpec
				{
					File = previewItemModel + "_c",
					ModelPath = previewItemModel,
					Tag = "item",
					Title = block.Title,
					Kind = "item",
					ScriptKey = block.Key,
					ScriptTitle = block.Title,
					ScriptStats = block.StatsJson,
					ScriptBehaviour = block.BehaviourJson,
					ScriptMatch = "script"
				};
				var loader = new PrefabLoader( this, spec );
				loader.Tags.Add( "item" );
				context.Add( ResourceType.PrefabFile, prefabPath, loader );
				itemCount++;
			}
		}
	}

	PrefabSpec BuildModelSpec( string file, string tag )
	{
		var modelPath = file[..^2];
		var title = TitleOf( file );
		var spec = new PrefabSpec
		{
			File = file,
			ModelPath = modelPath,
			Tag = tag,
			Title = title,
			Kind = tag,
			ScriptKey = Path.GetFileNameWithoutExtension( modelPath ),
			ScriptTitle = title
		};

		if ( tag == "weapon" )
		{
			var hero = Scripts.HeroForGunModel( modelPath );
			BlockScript block = null;
			if ( hero is not null )
			{
				spec.HeroKey = hero.Key;
				spec.HeroId = hero.HeroId;
				spec.GunModel = hero.GunModel;
				spec.GunAttachment = hero.GunAttachment;
				spec.GunEmbedded = hero.GunEmbedded;
				spec.WeaponSet = hero.WeaponSet;
				if ( !string.IsNullOrEmpty( hero.WeaponSet ) )
				{
					spec.ScriptKey = hero.WeaponSet;
					Scripts.TryGetBlock( hero.WeaponSet, out block );
				}
			}
			block ??= Scripts.ResolveBlockForModel( modelPath, "weapon" ) ?? Scripts.ResolveBlockForModel( modelPath );
			if ( block is not null )
			{
				spec.ScriptKey = block.Key;
				spec.ScriptTitle = block.Title;
				spec.ScriptStats = block.StatsJson;
				spec.ScriptBehaviour = block.BehaviourJson;
				if ( block.Kind.Equals( "weapon", StringComparison.OrdinalIgnoreCase ) && string.IsNullOrEmpty( spec.WeaponSet ) ) spec.WeaponSet = block.Key;
				spec.WeaponStats = block.StatsJson;
				spec.WeaponBehaviour = block.BehaviourJson;
			}
			spec.ScriptMatch = block is not null ? "script" : "none";
			return spec;
		}

		if ( tag == "npc" )
		{
			var unit = Scripts.FindNpcForModel( modelPath );
			if ( unit is not null )
			{
				spec.Kind = "npc";
				spec.ScriptMatch = DeadlockScriptDatabase.IsExactNpcModel( unit, modelPath ) ? "exact" : "fallback";
				spec.ScriptKey = unit.Key;
				spec.ScriptTitle = unit.Title;
				spec.ScriptStats = unit.StatsJson;
				spec.ScriptBehaviour = unit.BehaviourJson;
				spec.MaxHealth = DeadlockScriptDatabase.FloatStat( unit.StatsJson, "m_nMaxHealth", 100f );
				spec.SightRange = DeadlockScriptDatabase.FloatStat( unit.StatsJson, "m_flSightRangeNPCs", 1600f );
				spec.HearingRange = spec.SightRange * 0.7f;
				spec.MoveSpeed = DeadlockScriptDatabase.FloatStat( unit.StatsJson, "m_flRunSpeed", 248f );
				if ( modelPath.Contains( "neutral", StringComparison.OrdinalIgnoreCase ) ) spec.Team = "Neutral";
				else if ( modelPath.Contains( "amber", StringComparison.OrdinalIgnoreCase ) ) spec.Team = "Ally";
				else spec.Team = "Enemy";
			}
			else
			{
				spec.Kind = "npc_model";
				spec.ScriptMatch = "none";
				spec.MaxHealth = 100f;
				spec.SightRange = 1600f;
				spec.HearingRange = 1100f;
				spec.MoveSpeed = 248f;
				spec.ScriptKey = Path.GetFileNameWithoutExtension( modelPath );
				spec.ScriptTitle = title;
				spec.Team = modelPath.Contains( "neutral", StringComparison.OrdinalIgnoreCase ) ? "Neutral" : "Enemy";
			}
			return spec;
		}

		// Items/upgrades and abilities mounted from their effect/prop models.
		var preferred = tag == "item" ? "item" : "ability";
		var script = Scripts.ResolveBlockForModel( modelPath, preferred ) ?? Scripts.ResolveBlockForModel( modelPath );
		if ( script is not null )
		{
			spec.Kind = script.Kind;
			spec.ScriptKey = script.Key;
			spec.ScriptTitle = script.Title;
			spec.ScriptStats = script.StatsJson;
			spec.ScriptBehaviour = script.BehaviourJson;
			spec.ScriptMatch = script.StatsJson.Length > 2 || script.BehaviourJson.Length > 2 ? "script" : "none";
		}
		else
		{
			spec.ScriptMatch = "none";
		}
		return spec;
	}

	PrefabSpec BuildHeroSpec( HeroScript hero )
	{
		var title = $"{hero.Title} Bot";
		var spec = new PrefabSpec
		{
			File = hero.Model + "_c",
			ModelPath = hero.Model,
			Tag = "npc",
			Title = title,
			Kind = "hero_bot",
			ScriptKey = hero.Key,
			ScriptTitle = title,
			ScriptMatch = "exact",
			ScriptStats = hero.StatsJson,
			ScriptBehaviour = hero.BehaviourJson,
			HeroKey = hero.Key,
			HeroId = hero.HeroId,
			WeaponSet = hero.WeaponSet,
			GunModel = hero.GunModel,
			GunAttachment = hero.GunAttachment,
			GunEmbedded = hero.GunEmbedded,
			BotDifficulty = hero.BotDifficulty,
			Team = "Ally",
			MaxHealth = DeadlockScriptDatabase.FloatStat( hero.StatsJson, "EMaxHealth", 700f ),
			SightRange = 2500f,
			HearingRange = 1600f,
			FieldOfView = 200f,
			MoveSpeed = Math.Max( 120f, DeadlockScriptDatabase.FloatStat( hero.StatsJson, "EMaxMoveSpeed", 7.2f ) * 40f )
		};
		if ( Scripts.TryGetBlock( hero.WeaponSet, out var weaponBlock ) )
		{
			spec.WeaponStats = weaponBlock.StatsJson;
			spec.WeaponBehaviour = weaponBlock.BehaviourJson;
		}
		else if ( hero.StatsJson.Contains( "\"EMaxHealth\"" ) )
		{
			spec.ScriptStats = hero.StatsJson;
		}
		return spec;
	}

	static void ResolveHeroGun( Content content, HeroScript hero )
	{
		hero.GunModel = hero.Model;
		hero.GunEmbedded = true;
		hero.GunAttachment = "weapon_attach";

		var slash = hero.Model.LastIndexOf( '/' );
		if ( slash < 0 ) return;
		var folder = hero.Model[..( slash + 1 )];
		var heroStem = hero.ShortKey.ToLowerInvariant();
		string best = null;
		var bestScore = -1;
		foreach ( var file in content.FindFiles( folder, ".vmdl_c" ) )
		{
			if ( file.Equals( hero.Model + "_c", StringComparison.OrdinalIgnoreCase ) ) continue;
			var fileFolderEnd = file.LastIndexOf( '/' );
			if ( fileFolderEnd < 0 || !file[..( fileFolderEnd + 1 )].Equals( folder, StringComparison.OrdinalIgnoreCase ) ) continue;
			var stem = Path.GetFileNameWithoutExtension( file[..^2] ).ToLowerInvariant();
			var weaponish = stem.Contains( "_gun" ) || stem.Contains( "_sword" ) || stem.Contains( "_crossbow" ) || stem.StartsWith( "weapon_" ) || stem.Contains( "_weapon" );
			if ( !weaponish ) continue;
			if ( stem.Contains( "tip_fx" ) || stem.Contains( "fx_model" ) || stem.Contains( "particle" ) ) continue;
			var score = stem.Contains( heroStem ) ? 3 : 0;
			if ( stem.Contains( "gun" ) || stem.Contains( "sword" ) || stem.Contains( "crossbow" ) ) score++;
			if ( score > bestScore || ( score == bestScore && best is not null && file.Length < ( best + "_c" ).Length ) )
			{
				bestScore = score;
				best = file[..^2];
			}
		}
		if ( best is not null )
		{
			hero.GunModel = best;
			hero.GunEmbedded = false;
			hero.GunAttachment = "weapon_attach";
		}
	}

	static string ResolveItemPreviewModel( Content content )
	{
		const string preferred = "models/upgrades/magic_shield_segment_fx_model.vmdl";
		if ( content.Contains( preferred + "_c" ) ) return preferred;
		foreach ( var file in content.FindFiles( "models/items/", ".vmdl_c" ) )
			if ( file.Count( c => c == '/' ) == 2 ) return file[..^2];
		return null;
	}

	static bool TryClassify( string file, out string prefabPath, out string tag )
	{
		prefabPath = null;
		tag = null;
		var name = Path.GetFileNameWithoutExtension( file[..^2] );
		if ( IgnoredNameParts.Any( part => name.Contains( part, StringComparison.OrdinalIgnoreCase ) ) ) return false;

		if ( file.StartsWith( "models/npc/", StringComparison.OrdinalIgnoreCase ) || file.StartsWith( "models/npc_units/", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( !IsNpcModel( file ) ) return false;
			tag = "npc";
			prefabPath = $"entities/npcs/{Relative( file )}.prefab";
			return true;
		}

		if ( file.StartsWith( "models/weapons/", StringComparison.OrdinalIgnoreCase ) || file.StartsWith( "models/w_models/", StringComparison.OrdinalIgnoreCase )
			|| ( ( file.StartsWith( "models/heroes_wip/", StringComparison.OrdinalIgnoreCase ) || file.StartsWith( "models/heroes_staging/", StringComparison.OrdinalIgnoreCase ) )
				&& WeaponNameParts.Any( part => name.Contains( part, StringComparison.OrdinalIgnoreCase ) ) ) )
		{
			tag = "weapon";
			prefabPath = $"entities/weapons/{Relative( file )}.prefab";
			return true;
		}

		if ( file.StartsWith( "models/upgrades/", StringComparison.OrdinalIgnoreCase )
			|| ( file.StartsWith( "models/items/", StringComparison.OrdinalIgnoreCase ) && IsDirectChild( file ) ) )
		{
			tag = "item";
			prefabPath = $"entities/items/{Relative( file )}.prefab";
			return true;
		}

		if ( file.StartsWith( "models/abilities/", StringComparison.OrdinalIgnoreCase ) )
		{
			tag = "item";
			prefabPath = $"entities/abilities/{Relative( file )}.prefab";
			return true;
		}

		return false;
	}

	// NPC creatures and structures sit one folder below the NPC roots, or below npc_units/troopers.
	static bool IsNpcModel( string file )
	{
		var depth = file.Count( c => c == '/' );
		if ( file.StartsWith( "models/npc_units/troopers/", StringComparison.OrdinalIgnoreCase ) ) return depth == 4;
		return depth == 3;
	}

	static bool IsDirectChild( string file ) => file.Count( c => c == '/' ) == 2;

	// "models/npc/boss/boss.vmdl_c" -> "npc/boss/boss"
	static string Relative( string file ) => file[7..^7];

	static string TitleOf( string file )
	{
		var words = Path.GetFileNameWithoutExtension( file[..^2] ).Split( '_', StringSplitOptions.RemoveEmptyEntries );
		return string.Join( ' ', words.Select( word => char.ToUpperInvariant( word[0] ) + word[1..] ) );
	}
}
