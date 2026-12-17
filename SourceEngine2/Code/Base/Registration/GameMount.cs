using Sandbox;
using Sandbox.Mounting;
using System.Threading.Tasks;

namespace SourceEngine2.Base;

abstract partial class GameMount : BaseGameMount
{
	/// <inheritdoc/>
	public abstract override long? SteamAppId { get; }

	/// <summary>
	/// A directory VPK (e.g. game/hlvr/pak01_dir.vpk) or a loose s&amp;box assets folder,
	/// relative to the game's installation. Loose games can reference shared s&amp;box materials and textures.
	/// </summary>
	protected abstract string ContentPath { get; }

	/// <summary>Optional VPKs to search after the main archive, in priority order. Missing archives are skipped.</summary>
	protected virtual string[] DependencyArchives => ["game/core/pak01_dir.vpk"];

	/// <summary>Filter top-level map archives by name, without the extension.</summary>
	internal virtual bool IncludeMap( string name ) => true;

	internal virtual bool IsParticlePrefab( string path ) => false;

	/// <summary>Adds prefabs a game builds from its own content, such as spawnable NPCs or weapons.</summary>
	internal virtual void RegisterPrefabs( MountContext context, Content content ) { }

	/// <summary>An optional archive of additional resources specific to this map.</summary>
	internal virtual string GetMapDependencyArchive( string name, string worldFolder ) => null;

	internal virtual string[] SurfaceSoundBanks => [];
	internal virtual float SoundVolume( float volume ) => volume;
	internal virtual void ApplySurfaceSounds( string name, SurfaceLibrary library, ref Surface.SurfaceSoundCollection sounds ) { }

	internal ResourceLoader FindResource( string path ) => GetByPath( $"mount://{Ident}/{path}" );

	internal BaseFileSystem Files { get; private set; }
	Content content;

	protected byte[] ReadDependency( string path ) => content?.ReadDependency( path );

	protected sealed override void Initialize( InitializeContext context )
	{
		Files = SteamAppId is long appId ? context.GetFileSystem( appId ) : null;
		IsInstalled = Files is not null && (Files.FileExists( ContentPath ) || Files.DirectoryExists( ContentPath ));
	}

	protected override Task Mount( MountContext context )
	{
		content = new Content( this );
		content.Index( context, ContentPath, DependencyArchives );
		RegisterPrefabs( context, content );
		IsMounted = true;
		return Task.CompletedTask;
	}

	protected override void Shutdown()
	{
		content?.Dispose();
		content = null;
	}
}
