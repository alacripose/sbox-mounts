using Sandbox;
using Sandbox.Mounting;
using SourceEngine2.Base;
using SourceEngine2.Formats;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.Deadlock;

/// <summary>
/// Reads the Deadlock scripts mounted from the game archive and exposes the real
/// stats and behaviour used to build the NPC, hero bot, weapon, item/upgrade and ability prefabs.
/// </summary>
sealed class DeadlockScriptDatabase
{
	const string HeroesFile = "scripts/heroes.vdata_c";
	const string AbilitiesFile = "scripts/abilities.vdata_c";
	const string NpcUnitsFile = "scripts/npc_units.vdata_c";
	const string BotDifficultyFile = "scripts/bots/bot_difficulty.vdata_c";
	const string ItemsGameFile = "scripts/items/items_game.txt";

	public readonly Dictionary<string, BlockScript> Blocks = new( StringComparer.OrdinalIgnoreCase );
	public readonly Dictionary<string, HeroScript> Heroes = new( StringComparer.OrdinalIgnoreCase );
	public readonly Dictionary<string, List<string>> ModelRefs = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, List<NpcUnitScript>> npcByModel = new( StringComparer.OrdinalIgnoreCase );
	public readonly List<NpcUnitScript> NpcUnits = new();
	public readonly Dictionary<int, BotDifficultyScript> BotDifficulties = new();
	public readonly List<string> LoadedFiles = new();
	public string Summary { get; private set; } = "";

	public static DeadlockScriptDatabase Load( Content content )
	{
		var db = new DeadlockScriptDatabase();
		db.ReadAbilities( content );
		db.ReadNpcUnits( content );
		db.ReadBotDifficulties( content );
		db.ReadHeroes( content );
		if ( content?.Read( ItemsGameFile ) is { Length: > 0 } itemsGame )
			db.LoadedFiles.Add( $"{ItemsGameFile} ({itemsGame.Length} bytes)" );
		db.BuildSummary();
		return db;
	}

	public bool TryGetBlock( string key, out BlockScript block )
	{
		block = null;
		return !string.IsNullOrEmpty( key ) && Blocks.TryGetValue( key, out block );
	}

	public HeroScript HeroForGunModel( string modelPath )
	{
		if ( string.IsNullOrEmpty( modelPath ) ) return null;
		var stem = Path.GetFileNameWithoutExtension( modelPath ).ToLowerInvariant();
		HeroScript best = null;
		var bestScore = -1;
		foreach ( var hero in Heroes.Values )
		{
			if ( string.IsNullOrEmpty( hero.GunModel ) || !hero.GunModel.Equals( modelPath, StringComparison.OrdinalIgnoreCase ) ) continue;
			var score = 0;
			if ( stem.Contains( hero.ShortKey.ToLowerInvariant() ) ) score += 5;
			if ( !string.IsNullOrEmpty( hero.Model ) )
			{
				var slash = hero.Model.LastIndexOf( '/' );
				if ( slash > 0 )
				{
					var modelFolder = Path.GetFileName( hero.Model[..slash] ).ToLowerInvariant();
					if ( modelFolder.Length >= 3 && stem.Contains( modelFolder ) ) score += 3;
				}
				var modelStem = Path.GetFileNameWithoutExtension( hero.Model ).ToLowerInvariant();
				if ( modelStem.Length >= 3 && stem.Contains( modelStem ) ) score += 2;
			}
			if ( score > bestScore ) { bestScore = score; best = hero; }
		}
		return best;
	}

	public static bool IsExactNpcModel( NpcUnitScript unit, string modelPath )
	{
		if ( unit is null || string.IsNullOrEmpty( modelPath ) ) return false;
		var normalized = NormalizeModel( modelPath );
		return string.Equals( unit.Model, normalized, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( unit.AmberModel, normalized, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( unit.SapphireModel, normalized, StringComparison.OrdinalIgnoreCase );
	}

	public NpcUnitScript FindNpcForModel( string modelPath )
	{
		if ( string.IsNullOrEmpty( modelPath ) ) return null;
		if ( npcByModel.TryGetValue( modelPath, out var matches ) && matches.Count > 0 )
		{
			// Prefer the concrete unit key over a shared base definition.
			var best = matches.FirstOrDefault( m => !m.Key.EndsWith( "_base", StringComparison.OrdinalIgnoreCase ) && !m.Key.Equals( "weapon_base", StringComparison.OrdinalIgnoreCase ) );
			return best ?? matches[0];
		}
		return FindNpcFallback( modelPath );
	}

	/// <summary>Maps related NPC model variants (test/boss/structure models) to the matching npc_units script entry.</summary>
	NpcUnitScript FindNpcFallback( string modelPath )
	{
		var normalized = NormalizeModel( modelPath );
		var stem = Path.GetFileNameWithoutExtension( normalized ).ToLowerInvariant();
		var slash = normalized.LastIndexOf( '/' );
		var folder = slash > 0 ? Path.GetFileName( normalized[..slash] ).ToLowerInvariant() : "";
		string key = null;
		if ( stem.Contains( "ziplinecontainer" ) || stem.Contains( "zipline_container" ) ) key = "trooper_zipline_container";
		else if ( stem.Contains( "super_medic" ) || stem == "medic_model" ) key = "trooper_medic";
		else if ( stem.Contains( "melee" ) ) key = "trooper_melee";
		else if ( stem.Contains( "trooper_boss" ) ) key = "npc_barrack_boss";
		else if ( stem.Contains( "trooper_mid_boss" ) ) key = "npc_boss_tier1";
		else if ( stem.Contains( "trooper" ) ) key = "trooper_normal";
		else if ( stem.Contains( "boss_tier2_new" ) || stem == "boss_tier_02_sun_walker" ) key = "npc_boss_tier2";
		else if ( folder == "patron_sapphire" || stem == "patron_sapphire_body" ) key = "alt_npc_boss_tier3";
		else if ( stem.Contains( "pigeon" ) ) key = "neutral_rooftop_pigeon_weak";
		else if ( stem.Contains( "chest_mimic" ) ) key = "neutral_barrel_01_normal";
		else if ( stem.Contains( "sewer" ) ) key = "neutral_drain_creature_strong";
		else if ( stem.Contains( "hudsonshark" ) ) key = "neutral_dock_creature_strong";
		else if ( stem.Contains( "boss_defense" ) || stem.Contains( "boss_temple" ) || stem.Contains( "core_shrine" ) || stem.Contains( "end_core" )
			|| stem.Contains( "effigy" ) || stem.Contains( "shrine_sapphire" ) || stem.Contains( "t2_clock_tower" )
			|| folder.StartsWith( "core_", StringComparison.Ordinal ) ) key = "destroyable_building";
		if ( string.IsNullOrEmpty( key ) ) return null;
		return NpcUnits.FirstOrDefault( u => u.Key.Equals( key, StringComparison.OrdinalIgnoreCase ) );
	}

	/// <summary>Best script block for a model: direct model reference first, then a token match by kind.</summary>
	public BlockScript ResolveBlockForModel( string modelPath, string preferredKind = null )
	{
		if ( string.IsNullOrEmpty( modelPath ) ) return null;
		var normalized = NormalizeModel( modelPath );
		if ( ModelRefs.TryGetValue( normalized, out var refs ) && refs.Count > 0 )
		{
			BlockScript best = null;
			foreach ( var key in refs )
			{
				if ( !Blocks.TryGetValue( key, out var block ) ) continue;
				if ( preferredKind is not null && block.Kind.Equals( preferredKind, StringComparison.OrdinalIgnoreCase ) ) return block;
				best ??= block;
			}
			if ( preferredKind is null || best is null ) return best ?? Blocks[refs[0]];
		}

		var stem = Path.GetFileNameWithoutExtension( normalized ).ToLowerInvariant();
		var tokens = stem.Split( '_', StringSplitOptions.RemoveEmptyEntries )
			.Where( t => t.Length >= 3 && t is not ( "model" or "fx" or "the" or "weapon" or "w" ) )
			.ToList();
		if ( tokens.Count == 0 ) return null;

		BlockScript top = null;
		var topScore = 0;
		foreach ( var block in Blocks.Values )
		{
			if ( block.Kind.Equals( "weapon", StringComparison.OrdinalIgnoreCase ) && preferredKind is not null && preferredKind is not "weapon" ) continue;
			if ( preferredKind == "ability" && block.Kind.Equals( "item", StringComparison.OrdinalIgnoreCase ) ) continue;
			var key = block.Key.ToLowerInvariant();
			var score = 0;
			foreach ( var token in tokens )
				if ( key.Contains( token, StringComparison.Ordinal ) ) score++;
			if ( score == 0 ) continue;
			if ( key.Contains( stem, StringComparison.Ordinal ) ) score += 3;
			if ( preferredKind is not null && block.Kind.Equals( preferredKind, StringComparison.OrdinalIgnoreCase ) ) score += 2;
			if ( block.Key.EndsWith( "_base", StringComparison.OrdinalIgnoreCase ) || block.Key.Equals( "weapon_info_base", StringComparison.OrdinalIgnoreCase ) ) score -= 4;
			if ( score > topScore ) { topScore = score; top = block; }
		}
		return top;
	}

	public IEnumerable<BlockScript> ItemDefinitions()
	{
		foreach ( var block in Blocks.Values )
		{
			if ( !block.Kind.Equals( "item", StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( block.Key.Equals( "upgrade_base", StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( block.Key.StartsWith( "item_projectile_test", StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( block.Key.StartsWith( "upgrade_non_player_bonus", StringComparison.OrdinalIgnoreCase ) ) continue;
			yield return block;
		}
	}

	void BuildSummary()
	{
		var weapons = Blocks.Values.Count( b => b.Kind == "weapon" );
		var items = Blocks.Values.Count( b => b.Kind == "item" );
		var abilities = Blocks.Values.Count( b => b.Kind == "ability" );
		var withModels = Heroes.Values.Count( h => !string.IsNullOrEmpty( h.GunModel ) && !h.GunEmbedded );
		Summary = $"files={LoadedFiles.Count}; blocks={Blocks.Count} (weapon={weapons}, item={items}, ability={abilities}, modelRefs={ModelRefs.Count}); heroes={Heroes.Count} (standaloneGuns={withModels}); npcUnits={NpcUnits.Count}; botDifficulties={BotDifficulties.Count}";
	}

	// ---- file reading ----

	List<KV> ReadRoots( Content content, string file )
	{
		var roots = new List<KV>();
		if ( content is not null )
		{
			foreach ( var bytes in content.ReadLibraries( file ) )
			{
				if ( bytes is not { Length: > 0 } ) continue;
				try
				{
					var data = CompiledResource.Read( bytes ).ReadData();
					if ( data is not null ) roots.Add( data );
				}
				catch ( Exception ) { }
			}
			if ( roots.Count == 0 && content.Read( file ) is { Length: > 0 } single )
			{
				try
				{
					var data = CompiledResource.Read( single ).ReadData();
					if ( data is not null ) roots.Add( data );
				}
				catch ( Exception ) { }
			}
		}
		if ( roots.Count > 0 ) LoadedFiles.Add( $"{file} ({roots.Count} archive(s))" );
		return roots;
	}

	static KV Unwrap( KV root )
	{
		if ( root is null || root.Count != 1 ) return root;
		foreach ( var value in root.Values )
			if ( value is KV inner && inner.Count > 0 ) return inner;
		return root;
	}

	void ReadAbilities( Content content )
	{
		foreach ( var rawRoot in ReadRoots( content, AbilitiesFile ) )
		{
			var root = Unwrap( rawRoot );
			foreach ( var (key, value) in root )
			{
				if ( key.StartsWith( "_", StringComparison.Ordinal ) || key.Equals( "generic_data_type", StringComparison.OrdinalIgnoreCase ) ) continue;
				if ( value is not KV ) continue;
				if ( Blocks.ContainsKey( key ) ) continue;
				var block = ParseBlock( root, key );
				if ( block is not null ) Blocks[key] = block;
			}
		}
	}

	void ReadBotDifficulties( Content content )
	{
		foreach ( var rawRoot in ReadRoots( content, BotDifficultyFile ) )
		{
			var root = Unwrap( rawRoot );
			foreach ( var (key, value) in root )
			{
				if ( value is not KV kv ) continue;
				if ( Get( kv, "difficulty" ) is null && !key.Equals( "easy" ) && !key.Equals( "medium" ) && !key.Equals( "hard" ) ) continue;
				var stats = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
				foreach ( var (field, fieldValue) in kv )
				{
					var scalar = Scalar( fieldValue );
					if ( scalar is not null ) stats[field] = scalar;
				}
				var difficulty = (int)ParseFloat( GetStr( kv, "difficulty" ), DifficultyFromName( key ) );
				BotDifficulties[difficulty] = new BotDifficultyScript
				{
					Key = key,
					Name = key,
					Difficulty = difficulty,
					Stats = stats,
					StatsJson = ScriptJson.Stringify( stats )
				};
			}
		}
	}

	static int DifficultyFromName( string name ) => name.ToLowerInvariant() switch
	{
		"easy" => 1, "medium" => 2, "hard" => 3, "guided" => 5, _ => 2
	};

	BlockScript ParseBlock( KV root, string key )
	{
		if ( Get( root, key ) is not KV ) return null;
		var chain = Chain( root, key );
		if ( chain.Count == 0 ) return null;
		var leaf = chain[^1];
		var stats = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var behaviour = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var modelRefs = new List<string>();

		foreach ( var layer in chain )
		{
			CollectStatMaps( layer, stats );
			CollectModelRefs( layer, modelRefs, 0 );
		}

		var className = ResolveStr( chain, "_class" ) ?? "";
		var kind = KindOf( key, className );
		foreach ( var field in new[] { "m_eAbilityType", "m_eItemSlotType", "m_iItemTier", "m_iMaxLevel", "m_nAbilityPointsCost",
			"m_eAbilityActivation", "m_eAbilityTargetingLocation", "m_eAbilityTargetingShape", "m_AbilityBehaviorsBits",
			"m_strAbilityImage", "m_strShopIconLarge", "m_strCSSClass", "m_flBossDamageScale", "m_bStartTrained", "m_sCustomStackLabel", "m_strAG2SourceName" } )
		{
			var value = ResolveStr( chain, field );
			if ( !string.IsNullOrEmpty( value ) ) behaviour[field] = value;
		}
		behaviour["Class"] = className;
		behaviour["Kind"] = kind;
		behaviour["Key"] = key;
		if ( modelRefs.Count > 0 ) behaviour["ModelRefs"] = string.Join( ",", modelRefs.Distinct( StringComparer.OrdinalIgnoreCase ).Take( 6 ) );
		behaviour["Title"] = TitleFromKey( key );

		// Some direct scalar stats live on the entry itself rather than the property map.
		foreach ( var layer in chain )
		{
			foreach ( var (field, value) in layer )
			{
				if ( field.StartsWith( "m_fl", StringComparison.OrdinalIgnoreCase ) || field.StartsWith( "m_i", StringComparison.OrdinalIgnoreCase )
					|| field.StartsWith( "m_n", StringComparison.OrdinalIgnoreCase ) )
				{
					if ( stats.ContainsKey( field ) ) continue;
					var scalar = Scalar( value );
					if ( scalar is not null && scalar.Length < 80 ) stats[field] = scalar;
				}
			}
		}

		var block = new BlockScript
		{
			Key = key,
			Title = TitleFromKey( key ),
			ClassName = className,
			Kind = kind,
			Stats = stats,
			Behaviour = behaviour,
			ModelRefs = modelRefs.Distinct( StringComparer.OrdinalIgnoreCase ).ToList(),
			StatsJson = ScriptJson.Stringify( stats ),
			BehaviourJson = ScriptJson.Stringify( behaviour )
		};
		foreach ( var reference in block.ModelRefs )
		{
			if ( !ModelRefs.TryGetValue( reference, out var list ) )
				ModelRefs[reference] = list = new List<string>();
			if ( !list.Contains( key, StringComparer.OrdinalIgnoreCase ) ) list.Add( key );
		}
		return block;
	}

	static string KindOf( string key, string className )
	{
		if ( key.StartsWith( "citadel_weapon_", StringComparison.OrdinalIgnoreCase ) || className.Contains( "primary_weapon", StringComparison.OrdinalIgnoreCase ) ) return "weapon";
		if ( key.StartsWith( "upgrade_", StringComparison.OrdinalIgnoreCase ) || key.Equals( "upgrade_base", StringComparison.OrdinalIgnoreCase )
			|| className.Equals( "citadel_item", StringComparison.OrdinalIgnoreCase ) ) return "item";
		return "ability";
	}

	static void CollectStatMaps( KV layer, Dictionary<string, string> stats )
	{
		if ( Get( layer, "m_mapAbilityProperties" ) is KV props )
		{
			foreach ( var (name, raw) in props )
			{
				var value = raw is KV prop ? Scalar( Get( prop, "m_strValue" ) ?? Get( prop, "m_flValue" ) ?? Get( prop, "m_iValue" ) ) : Scalar( raw );
				if ( value is not null ) stats[name] = value;
			}
		}
		if ( Get( layer, "m_mapWeaponInfos" ) is KV weapons )
		{
			foreach ( var (slot, raw) in weapons )
			{
				if ( raw is not KV weapon ) continue;
				foreach ( var (field, fieldValue) in weapon )
				{
					var scalar = Scalar( fieldValue );
					if ( scalar is not null ) stats[$"Weapon.{slot}.{field}"] = scalar;
				}
			}
		}
	}

	static void CollectModelRefs( object value, List<string> refs, int depth )
	{
		if ( depth > 14 || value is null ) return;
		if ( value is string text )
		{
			var clean = CleanResource( text );
			if ( clean.StartsWith( "models/", StringComparison.OrdinalIgnoreCase ) && clean.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) )
				refs.Add( NormalizeModel( clean ) );
			return;
		}
		if ( value is KV map )
		{
			foreach ( var item in map.Values ) CollectModelRefs( item, refs, depth + 1 );
			return;
		}
		if ( value is IEnumerable list and not string )
			foreach ( var item in list ) CollectModelRefs( item, refs, depth + 1 );
	}

	// ---- heroes ----

	void ReadHeroes( Content content )
	{
		foreach ( var rawRoot in ReadRoots( content, HeroesFile ) )
		{
			var root = Unwrap( rawRoot );
			foreach ( var (key, value) in root )
			{
				if ( !key.StartsWith( "hero_", StringComparison.OrdinalIgnoreCase ) || key.Equals( "hero_base", StringComparison.OrdinalIgnoreCase ) ) continue;
				if ( value is not KV || Heroes.ContainsKey( key ) ) continue;
				var hero = ParseHero( root, key );
				if ( hero is not null ) Heroes[key] = hero;
			}
		}
	}

	HeroScript ParseHero( KV root, string key )
	{
		var chain = Chain( root, key );
		if ( chain.Count == 0 ) return null;
		var model = NormalizeModel( ResolveStr( chain, "m_strModelName" ) ?? ResolveStr( chain, "m_strWIPModelName" ) );
		if ( string.IsNullOrEmpty( model ) || !model.StartsWith( "models/", StringComparison.OrdinalIgnoreCase ) ) return null;

		var shortKey = key.StartsWith( "hero_", StringComparison.OrdinalIgnoreCase ) ? key[5..] : key;
		var stats = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var behaviour = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var bound = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );

		foreach ( var layer in chain )
		{
			if ( Get( layer, "m_mapStartingStats" ) is KV starting )
			{
				foreach ( var (field, value) in starting )
				{
					var scalar = Scalar( value );
					if ( scalar is not null ) stats[field] = scalar;
				}
			}
			if ( Get( layer, "m_mapBoundAbilities" ) is KV abilities )
			{
				foreach ( var (slot, value) in abilities )
				{
					var scalar = Scalar( value );
					if ( scalar is not null ) { bound[slot] = scalar; behaviour[$"Bound.{slot}"] = scalar; }
				}
			}
		}

		foreach ( var field in new[] { "m_HeroID", "m_nComplexity", "m_nAllyBotDifficulty", "m_nEnemyBotDifficulty", "m_nModelSkin" } )
		{
			var value = ResolveStr( chain, field );
			if ( !string.IsNullOrEmpty( value ) ) stats[field] = value;
		}
		foreach ( var field in new[] { "m_strHeroSortName", "m_strHeroSearchName", "m_strHeroGender", "m_strWeaponImage", "m_strGunTag",
			"m_eWeaponAttributes", "m_bBotSelectable", "_not_pickable", "m_bDisabled", "m_bInDevelopment", "m_bNeedsTesting", "m_bLimitedTesting",
			"m_strIconHeroCard", "m_strIconImageSmall", "m_strUIPortraitMap" } )
		{
			var value = ResolveStr( chain, field );
			if ( !string.IsNullOrEmpty( value ) ) behaviour[field] = value;
		}

		var weaponSet = bound.GetValueOrDefault( "ESlot_Weapon_Primary" );
		if ( string.IsNullOrEmpty( weaponSet ) || !weaponSet.StartsWith( "citadel_weapon_", StringComparison.OrdinalIgnoreCase ) )
			weaponSet = bound.Values.FirstOrDefault( v => v.StartsWith( "citadel_weapon_", StringComparison.OrdinalIgnoreCase ) );
		if ( string.IsNullOrEmpty( weaponSet ) ) weaponSet = ResolveStr( chain, "ESlot_Weapon_Primary" );
		if ( string.IsNullOrEmpty( weaponSet ) )
		{
			foreach ( var layer in chain )
			{
				if ( Get( layer, "m_strWeaponImage" ) is null ) continue;
				var candidate = layer.Values.OfType<string>().FirstOrDefault( v => v.StartsWith( "citadel_weapon_", StringComparison.OrdinalIgnoreCase ) );
				if ( !string.IsNullOrEmpty( candidate ) ) { weaponSet = candidate; break; }
			}
		}

		var allyDifficulty = (int)ParseFloat( ResolveStr( chain, "m_nAllyBotDifficulty" ), 1 );
		var enemyDifficulty = (int)ParseFloat( ResolveStr( chain, "m_nEnemyBotDifficulty" ), allyDifficulty );
		var difficultyIndex = BotDifficulties.ContainsKey( enemyDifficulty ) ? enemyDifficulty : allyDifficulty;
		BotDifficultyScript difficulty = null;
		BotDifficulties.TryGetValue( difficultyIndex, out difficulty );
		var difficultyName = difficulty?.Name ?? ( difficultyIndex == 1 ? "easy" : difficultyIndex == 3 ? "hard" : "medium" );
		behaviour["m_nAllyBotDifficulty"] = allyDifficulty.ToString( CultureInfo.InvariantCulture );
		behaviour["m_nEnemyBotDifficulty"] = enemyDifficulty.ToString( CultureInfo.InvariantCulture );
		behaviour["BotDifficulty"] = difficultyName;
		behaviour["BotDifficultyIndex"] = difficultyIndex.ToString( CultureInfo.InvariantCulture );
		if ( difficulty is not null )
		{
			foreach ( var (field, value) in difficulty.Stats ) stats[$"Bot.{field}"] = value;
			behaviour["BotDifficultyStats"] = difficulty.StatsJson;
		}

		behaviour["Model"] = model;
		if ( !string.IsNullOrEmpty( weaponSet ) )
		{
			behaviour["WeaponSet"] = weaponSet;
			behaviour["WeaponSetTitle"] = TitleFromKey( weaponSet );
		}
		behaviour["Title"] = TitleFromKey( shortKey );
		behaviour["Key"] = key;

		return new HeroScript
		{
			Key = key,
			ShortKey = shortKey,
			Title = TitleFromKey( shortKey ),
			HeroId = (int)ParseFloat( ResolveStr( chain, "m_HeroID" ), 0 ),
			Model = model,
			WeaponSet = weaponSet,
			WeaponImage = ResolveStr( chain, "m_strWeaponImage" ),
			GunTag = ResolveStr( chain, "m_strGunTag" ),
			WeaponAttributes = ResolveStr( chain, "m_eWeaponAttributes" ),
			AllyBotDifficulty = allyDifficulty,
			EnemyBotDifficulty = enemyDifficulty,
			BotDifficulty = difficultyName,
			BoundAbilities = bound,
			Stats = stats,
			Behaviour = behaviour,
			StatsJson = ScriptJson.Stringify( stats ),
			BehaviourJson = ScriptJson.Stringify( behaviour )
		};
	}

	// ---- NPC units ----

	void ReadNpcUnits( Content content )
	{
		foreach ( var rawRoot in ReadRoots( content, NpcUnitsFile ) )
		{
			var root = Unwrap( rawRoot );
			foreach ( var (key, value) in root )
			{
				if ( value is not KV || key.Equals( "generic_data_type", StringComparison.OrdinalIgnoreCase ) ) continue;
				var unit = ParseNpcUnit( root, key );
				if ( unit is null ) continue;
				NpcUnits.Add( unit );
				foreach ( var model in new[] { unit.Model, unit.AmberModel, unit.SapphireModel } )
				{
					if ( string.IsNullOrEmpty( model ) ) continue;
					if ( !npcByModel.TryGetValue( model, out var list ) ) npcByModel[model] = list = new List<NpcUnitScript>();
					list.Add( unit );
				}
			}
		}
	}

	NpcUnitScript ParseNpcUnit( KV root, string key )
	{
		var chain = Chain( root, key );
		if ( chain.Count == 0 ) return null;
		var model = NormalizeModel( ResolveStr( chain, "m_sModelName" ) );
		var amber = NormalizeModel( ResolveStr( chain, "m_sAmberModelName" ) );
		var sapphire = NormalizeModel( ResolveStr( chain, "m_sSapphireModelName" ) );
		if ( string.IsNullOrEmpty( model ) && string.IsNullOrEmpty( amber ) && string.IsNullOrEmpty( sapphire ) ) return null;

		var stats = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var behaviour = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var modelRefs = new List<string>();
		foreach ( var layer in chain )
		{
			CollectStatMaps( layer, stats );
			CollectModelRefs( layer, modelRefs, 0 );
			foreach ( var (field, value) in layer )
			{
				if ( field.StartsWith( "_", StringComparison.Ordinal ) ) continue;
				var lower = field.ToLowerInvariant();
				var wanted = ( lower.StartsWith( "m_n" ) || lower.StartsWith( "m_fl" ) || lower.StartsWith( "m_i" ) || lower.StartsWith( "m_b" ) )
					&& !lower.Contains( "particle" ) && !lower.Contains( "sound" )
					|| field is "m_sLocUnitName" or "m_sDefaultMaterialGroupName" or "m_sEnemyMaterialGroupName" or "m_sTeam1MaterialGroupName" or "m_sTeam2MaterialGroupName" or "m_navHull";
				if ( !wanted ) continue;
				var scalar = Scalar( value );
				if ( scalar is not null && scalar.Length < 100 ) stats[field] = scalar;
			}
		}
		var className = ResolveStr( chain, "_class" ) ?? "";
		behaviour["Class"] = className;
		behaviour["Key"] = key;
		behaviour["Title"] = TitleFromKey( key );
		if ( !string.IsNullOrEmpty( model ) ) behaviour["Model"] = model;
		if ( !string.IsNullOrEmpty( amber ) ) behaviour["AmberModel"] = amber;
		if ( !string.IsNullOrEmpty( sapphire ) ) behaviour["SapphireModel"] = sapphire;
		if ( modelRefs.Count > 0 ) behaviour["ModelRefs"] = string.Join( ",", modelRefs.Distinct( StringComparer.OrdinalIgnoreCase ).Take( 6 ) );

		return new NpcUnitScript
		{
			Key = key,
			Title = TitleFromKey( key ),
			ClassName = className,
			Model = model,
			AmberModel = amber,
			SapphireModel = sapphire,
			Stats = stats,
			Behaviour = behaviour,
			StatsJson = ScriptJson.Stringify( stats ),
			BehaviourJson = ScriptJson.Stringify( behaviour )
		};
	}

	// ---- KV helpers ----

	static object Get( KV kv, string key )
	{
		if ( kv is null || key is null ) return null;
		if ( kv.TryGetValue( key, out var direct ) ) return direct;
		foreach ( var (candidate, value) in kv )
			if ( string.Equals( candidate, key, StringComparison.OrdinalIgnoreCase ) ) return value;
		return null;
	}

	static string GetStr( KV kv, string key ) => Scalar( Get( kv, key ) );

	static string ResolveStr( List<KV> chain, string key )
	{
		for ( int i = chain.Count - 1; i >= 0; i-- )
		{
			var value = Scalar( Get( chain[i], key ) );
			if ( value is not null ) return value;
		}
		return null;
	}

	static List<KV> Chain( KV root, string key )
	{
		var result = new List<KV>();
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var currentKey = key;
		while ( !string.IsNullOrEmpty( currentKey ) && seen.Add( currentKey ) && Get( root, currentKey ) is KV current )
		{
			result.Add( current );
			currentKey = GetStr( current, "_base" );
		}
		result.Reverse();
		return result;
	}

	static string Scalar( object value )
	{
		if ( value is null ) return null;
		if ( value is string s ) return CleanResource( s );
		if ( value is bool b ) return b ? "true" : "false";
		if ( value is float f ) return f.ToString( "0.######", CultureInfo.InvariantCulture );
		if ( value is double d ) return d.ToString( "0.######", CultureInfo.InvariantCulture );
		if ( value is decimal m ) return m.ToString( "0.######", CultureInfo.InvariantCulture );
		if ( value is IFormattable formattable && value is not KV && value is not IEnumerable )
			return formattable.ToString( null, CultureInfo.InvariantCulture );
		if ( value is KV || ( value is IEnumerable && value is not string ) ) return null;
		return value.ToString();
	}

	static string CleanResource( string text )
	{
		if ( text is null ) return null;
		text = text.Trim();
		if ( text.StartsWith( "resource_name:", StringComparison.OrdinalIgnoreCase ) )
		{
			var quote = text.IndexOf( '"' );
			var end = text.LastIndexOf( '"' );
			if ( quote >= 0 && end > quote ) return text.Substring( quote + 1, end - quote - 1 ).Replace( '\\', '/' );
		}
		if ( text.Length >= 2 && text[0] == '"' && text[^1] == '"' ) text = text[1..^1];
		return text.Replace( '\\', '/' );
	}

	static string NormalizeModel( string path )
	{
		if ( string.IsNullOrEmpty( path ) ) return path;
		path = CleanResource( path ).Trim();
		if ( path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) path = path[..^2];
		return path.Replace( '\\', '/' ).TrimStart( '/' );
	}

	static float ParseFloat( string text, float fallback )
	{
		if ( string.IsNullOrWhiteSpace( text ) ) return fallback;
		text = text.Trim();
		if ( float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact ) ) return exact;
		var buffer = new StringBuilder();
		foreach ( var c in text )
		{
			if ( char.IsDigit( c ) || c == '.' || c == '-' || ( c == 'e' || c == 'E' ) ) buffer.Append( c );
			else if ( buffer.Length > 0 ) break;
		}
		return float.TryParse( buffer.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var leading ) ? leading : fallback;
	}

	public static float FloatStat( string statsJson, string key, float fallback )
	{
		var value = ScriptJson.Get( statsJson, key );
		return ParseFloat( value, fallback );
	}

	public static string TitleFromKey( string key )
	{
		if ( string.IsNullOrEmpty( key ) ) return key;
		var text = key;
		foreach ( var prefix in new[] { "citadel_weapon_", "citadel_ability_", "ability_melee_", "ability_", "upgrade_", "citadel_", "hero_", "ability" } )
		{
			if ( text.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) { text = text[prefix.Length..]; break; }
		}
		if ( text.EndsWith( "_set", StringComparison.OrdinalIgnoreCase ) ) text = text[..^4] + "_weapon_set";
		var words = text.Split( '_', StringSplitOptions.RemoveEmptyEntries );
		return string.Join( ' ', words.Select( word => word.Length == 0 ? word : char.ToUpperInvariant( word[0] ) + word[1..] ) );
	}
}

sealed class BlockScript
{
	public string Key;
	public string Title;
	public string ClassName;
	public string Kind;
	public Dictionary<string, string> Stats;
	public Dictionary<string, string> Behaviour;
	public List<string> ModelRefs;
	public string StatsJson;
	public string BehaviourJson;
}

sealed class HeroScript
{
	public string Key;
	public string ShortKey;
	public string Title;
	public int HeroId;
	public string Model;
	public string WeaponSet;
	public string WeaponImage;
	public string GunTag;
	public string WeaponAttributes;
	public int AllyBotDifficulty;
	public int EnemyBotDifficulty;
	public string BotDifficulty;
	public Dictionary<string, string> BoundAbilities;
	public Dictionary<string, string> Stats;
	public Dictionary<string, string> Behaviour;
	public string StatsJson;
	public string BehaviourJson;
	public string GunModel;
	public bool GunEmbedded;
	public string GunAttachment = "weapon_attach";
}

sealed class NpcUnitScript
{
	public string Key;
	public string Title;
	public string ClassName;
	public string Model;
	public string AmberModel;
	public string SapphireModel;
	public Dictionary<string, string> Stats;
	public Dictionary<string, string> Behaviour;
	public string StatsJson;
	public string BehaviourJson;
}

sealed class BotDifficultyScript
{
	public string Key;
	public string Name;
	public int Difficulty;
	public Dictionary<string, string> Stats;
	public string StatsJson;
}

/// <summary>Small deterministic JSON writer for string maps and a reader for one key.</summary>
static class ScriptJson
{
	public static string Stringify( IDictionary<string, string> map )
	{
		if ( map is null || map.Count == 0 ) return "{}";
		var builder = new StringBuilder();
		builder.Append( '{' );
		var first = true;
		foreach ( var key in map.Keys.OrderBy( k => k, StringComparer.Ordinal ) )
		{
			if ( !first ) builder.Append( ',' );
			first = false;
			AppendString( builder, key );
			builder.Append( ':' );
			AppendString( builder, map[key] ?? "" );
		}
		builder.Append( '}' );
		return builder.ToString();
	}

	static void AppendString( StringBuilder builder, string value )
	{
		builder.Append( '"' );
		foreach ( var c in value )
		{
			switch ( c )
			{
				case '"': builder.Append( "\\\"" ); break;
				case '\\': builder.Append( "\\\\" ); break;
				case '\n': builder.Append( "\\n" ); break;
				case '\r': builder.Append( "\\r" ); break;
				case '\t': builder.Append( "\\t" ); break;
				default:
					if ( c < 32 ) builder.Append( "\\u" ).Append( ( (int)c ).ToString( "x4", CultureInfo.InvariantCulture ) );
					else builder.Append( c );
					break;
			}
		}
		builder.Append( '"' );
	}

	public static string Get( string json, string key )
	{
		if ( string.IsNullOrEmpty( json ) || string.IsNullOrEmpty( key ) ) return null;
		var token = "\"" + Escape( key ) + "\":\"";
		var start = json.IndexOf( token, StringComparison.Ordinal );
		if ( start < 0 ) return null;
		start += token.Length;
		var builder = new StringBuilder();
		for ( int i = start; i < json.Length; i++ )
		{
			var c = json[i];
			if ( c == '"' ) break;
			if ( c == '\\' && i + 1 < json.Length )
			{
				i++;
				var escaped = json[i];
				builder.Append( escaped switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => escaped } );
			}
			else builder.Append( c );
		}
		return builder.ToString();
	}

	static string Escape( string value )
	{
		var builder = new StringBuilder();
		foreach ( var c in value )
		{
			if ( c is '"' or '\\' ) builder.Append( '\\' ).Append( c );
			else builder.Append( c );
		}
		return builder.ToString();
	}
}
