using Sandbox;
using Sandbox.Mounting;
using System;
using System.Collections.Generic;
using System.IO;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.Base;

// Loaders keep their own mount lifetime. Refreshing the game can never redirect a read to a new archive.
sealed class Content( GameMount mount, string scope = null, Content parent = null ) : IDisposable, IVpkFilter, IResourceSource
{
	readonly BaseFileSystem files = mount.Files;
	volatile List<VpkFile> archives = [];
	BaseFileSystem loose;
	bool hasNativeAnimations, hasVnmAnimations;

	PropLibrary props;
	public PropLibrary Props => parent?.Props ?? (props ??= new PropLibrary( this ));

	SurfaceLibrary surfaces;
	readonly Dictionary<uint, string> nativeSurfaces = new();

	public Surface ResolveSurface( uint hash )
	{
		if ( parent is not null ) return parent.ResolveSurface( hash );
		if ( nativeSurfaces.TryGetValue( hash, out var path ) ) return GameResource.Load<Surface>( path );
		if ( surfaces?.Resolve( hash ) is { } mounted ) return mounted;
		foreach ( var surface in ResourceLibrary.GetAll<Surface>() )
			if ( surface.NameHash == hash ) return surface;

		return SurfaceMaterial.FindFallback( hash );
	}

	public IEnumerable<byte[]> ReadLibraries( string file )
	{
		if ( archives is not { } sources ) yield break;
		foreach ( var archive in sources )
			if ( archive.Read( file ) is { } bytes ) yield return bytes;
	}

	/// <summary>Archive files under a folder with a suffix such as ".vmdl_c", for content a mount builds into other resources.</summary>
	public IEnumerable<string> FindFiles( string folder, string suffix )
	{
		if ( archives is not { } sources ) yield break;
		foreach ( var archive in sources )
			foreach ( var file in archive.Files )
				if ( file.StartsWith( folder, StringComparison.OrdinalIgnoreCase ) && file.EndsWith( suffix, StringComparison.OrdinalIgnoreCase ) )
					yield return file;
	}

	public bool IsDisposed => archives is null;

	public void Index( MountContext context, string path, string[] dependencies )
	{
		if ( files.DirectoryExists( path ) )
		{
			loose = files.CreateSubSystem( path );
			RegisterMaps( context, path );
			Register( context, loose.FindFile( "/", "*_c", recursive: true ) );
			return;
		}

		Register( context, AddArchive( path ) );
		RegisterMaps( context, Path.GetDirectoryName( path ) );
		foreach ( var dependency in dependencies )
			if ( files.FileExists( dependency ) ) Register( context, AddArchive( dependency ) );
	}

	void RegisterMaps( MountContext context, string root )
	{
		var folder = $"{root}/maps";
		if ( files.DirectoryExists( folder ) )
		{
			foreach ( var path in files.FindFile( folder, "*.vpk", recursive: false ) )
				RegisterMap( context, $"{folder}/{Path.GetFileName( path )}", false );
		}
	}

	void RegisterMap( MountContext context, string path, bool packed )
	{
		var name = Path.GetFileNameWithoutExtension( path );
		if ( name.EndsWith( "_dir", StringComparison.OrdinalIgnoreCase ) || !mount.IncludeMap( name ) ) return;

		// A numbered map is only a split VPK part if its directory archive exists alongside it.
		var separator = name.LastIndexOf( '_' );
		if ( separator >= 0 && name.Length - separator >= 4 && !name.AsSpan( separator + 1 ).ContainsAnyExceptInRange( '0', '9' ) )
		{
			var directory = path[..path.LastIndexOf( '_' )] + "_dir.vpk";
			if ( packed ? Contains( directory ) : files.FileExists( directory ) ) return;
		}

		context.Add( ResourceType.Scene, $"maps/{name}", new WorldScene( this, path, packed ) );
	}

	public bool Contains( string file, bool includeParents = false )
	{
		if ( archives is not { } sources ) return false;
		if ( loose is not null ) return loose.FileExists( file );
		for ( int i = 0; i < sources.Count; i++ )
			if ( sources[i].Contains( file ) ) return true;
		return includeParents && parent?.Contains( file, includeParents: true ) == true;
	}

	public IEnumerable<string> AddArchive( string path, bool packed = false )
	{
		var archive = packed ? VpkFile.Open( parent.Read( path ) ?? throw new FileNotFoundException( path ) )
			: VpkFile.Open( files, path, parent is null ? this : null );
		archives.Add( archive );
		return archive.Files;
	}

	bool IVpkFilter.IncludeFolder( string extension, string folder )
	{
		if ( extension is "vdata_c" or "txt" ) return folder.Equals( "scripts", StringComparison.OrdinalIgnoreCase ) || folder.StartsWith( "scripts/", StringComparison.OrdinalIgnoreCase );
		if ( extension == "vsurf_c" ) return true;
		if ( extension == "vsndevts_c" ) return folder == "soundevents" || folder.StartsWith( "soundevents/", StringComparison.Ordinal );
		if ( extension == "vpk" ) return folder == "maps";
		// Keep private model and map dependencies available without registering them as standalone resources.
		if ( extension is "vmesh_c" or "vphys_c" or "vmorf_c" or "vagrp_c" or "vanim_c" or "vpost_c" or "vsnap_c" ) return true;
		return ResourceKind( extension ) is not null && !folder.Equals( "panorama", StringComparison.OrdinalIgnoreCase )
			&& !folder.StartsWith( "panorama/", StringComparison.OrdinalIgnoreCase );
	}

	public static ResourceType? ResourceKind( ReadOnlySpan<char> extension ) => extension switch
	{
		"vpcf_c" => ResourceType.PrefabFile,
		"vtex_c" => ResourceType.Texture,
		"vmat_c" => ResourceType.Material,
		"vmdl_c" => ResourceType.Model,
		"vsnd_c" => ResourceType.Sound,
		"vnmclip_c" or "anim_c" => ResourceType.AnimationClip,
		"vnmskel_c" or "skel_c" => ResourceType.AnimationSkeleton,
		_ => null
	};

	void Register( MountContext context, IEnumerable<string> paths )
	{
		foreach ( var path in paths )
		{
			var extension = Path.GetExtension( path.AsSpan() );
			if ( extension is ".vpk" && loose is null && archives.Count == 1 ) RegisterMap( context, path, true );
			if ( extension is ".vsurf_c" && surfaces is null )
			{
				surfaces = new SurfaceLibrary( this, path, mount );
				context.Add( ResourceType.Binary, path[..^2], surfaces );
			}
			if ( loose is not null && extension is ".prefab_c" && mount.IsParticlePrefab( path ) )
				context.Add( ResourceType.PrefabFile, path[..^2], new NativeParticleLoader( this, path ) );

			if ( loose is not null && extension is ".surface_c" or ".sound_c" )
			{
				var loader = new NativeResourceLoader( this, path );
				context.Add( ResourceType.GameResource, path[..^2], loader );
				if ( extension is ".surface_c" )
					nativeSurfaces.TryAdd( new StringToken( Path.GetFileNameWithoutExtension( path ) ).Value, $"mount://{mount.Ident}/{path[..^2]}" );
			}
			if ( extension.IsEmpty || ResourceKind( extension[1..] ) is not { } type ) continue;
			if ( loose is not null && path.StartsWith( "panorama/", StringComparison.OrdinalIgnoreCase ) ) continue;
			// VMix graphs have the same extension as sounds, but no audio stream.
			if ( type == ResourceType.Sound && path.StartsWith( "sounds/graphs/", StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( Shadowed( path ) ) continue;

			var name = extension switch
			{
				".vnmclip_c" => Path.ChangeExtension( path, ".anim" ),
				".vnmskel_c" => Path.ChangeExtension( path, ".skel" ),
				_ => path[..^2]
			};

			// Only mixed formats can map different files to one .anim or .skel path.
			if ( type is ResourceType.AnimationClip or ResourceType.AnimationSkeleton )
			{
				if ( extension is ".vnmclip_c" or ".vnmskel_c" ) hasVnmAnimations = true;
				else hasNativeAnimations = true;
				if ( hasVnmAnimations && hasNativeAnimations && mount.FindResource( name ) is not null ) continue;
			}

			context.Add( type, name, CreateLoader( type, path ) );
		}
	}

	public ResourceLoader CreateLoader( ResourceType type, string path ) => type switch
	{
		ResourceType.PrefabFile => new ParticleLoader( this, path ),
		ResourceType.Model => new ModelLoader( this, path ),
		ResourceType.Sound => new SoundLoader( this, path ),
		ResourceType.AnimationClip or ResourceType.AnimationSkeleton => new AnimationLoader( this, path ),
		ResourceType.Material => new MaterialLoader( this, path ),
		ResourceType.Texture => new TextureLoader( this, path ),
		_ => throw new ArgumentOutOfRangeException( nameof( type ) )
	};

	public string FindDependency( string path, ResourceType type )
	{
		if ( string.IsNullOrEmpty( path ) ) return null;
		path = path.Replace( '\\', '/' ).TrimStart( '/' );
		var name = type == ResourceType.PrefabFile ? path + ".prefab" : path;
		// Resolving entity fields must not register every referenced file as a child.
		// The first actual load will ask the scene for its loader.
		if ( scope is not null )
			return Contains( path + "_c" ) ? $"{scope}/{name}" : parent.FindDependency( path, type );

		var entry = mount.FindResource( name );
		if ( entry is not null ) return entry.Type == type ? entry.Path : null;
		return loose is not null && type is ResourceType.Material or ResourceType.Texture ? path : null;
	}

	public string FindMaterial( string modelPath, string path )
	{
		if ( FindDependency( path, ResourceType.Material ) is { } original ) return original;
		foreach ( var fallback in mount.GetMaterialFallbacks( modelPath, path ) )
			if ( FindDependency( fallback, ResourceType.Material ) is { } material ) return material;

		return null;
	}

	bool Shadowed( string path )
	{
		var packages = archives;
		for ( int i = 0; i < packages.Count - 1; i++ )
			if ( packages[i].Contains( path ) ) return true;
		return false;
	}

	public Texture ReadTexture( string name, string path )
	{
		if ( archives is not { } source ) return null;
		if ( loose is not null ) return Read( path ) is { } bytes ? CompiledTexture.Load( name, bytes ) : null;
		foreach ( var archive in source )
			if ( archive.Contains( path ) ) return CompiledTexture.Load( name, archive, path );
		return null;
	}

	public byte[] ReadDependency( string path ) => Read( path + "_c" );

	public Dictionary<string, KV> ReadSoundEvents( params string[] banks )
	{
		var result = new Dictionary<string, KV>( StringComparer.OrdinalIgnoreCase );
		foreach ( var bank in banks )
		{
			if ( ReadDependency( $"soundevents/{bank}.vsndevts" ) is not { } bytes ) continue;
			foreach ( var (name, value) in CompiledResource.Read( bytes ).ReadData() )
				if ( value is KV data ) result.TryAdd( name, data );
		}
		return result;
	}

	public byte[] Read( string file )
	{
		var sources = archives;
		if ( sources is null ) return null;
		if ( loose is not null )
		{
			if ( !loose.FileExists( file ) ) return null;
			using var stream = loose.OpenRead( file );
			var bytes = new byte[stream.Length];
			stream.ReadExactly( bytes );
			return bytes;
		}
		for ( int i = 0; i < sources.Count; i++ )
			if ( sources[i].Read( file ) is { } bytes ) return bytes;
		return parent?.Read( file );
	}

	public void Dispose()
	{
		var sources = archives;
		archives = null;
		if ( sources is null ) return;
		foreach ( var archive in sources ) archive.Dispose();
	}
}
