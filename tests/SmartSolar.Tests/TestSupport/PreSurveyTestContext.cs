using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using SmartSolar.Modules.Catalog.Constants;
using SmartSolar.Modules.Catalog.Entities;
using SmartSolar.Modules.Catalog.Enums;
using SmartSolar.Modules.PreSurvey.Surface;
using SmartSolar.Modules.SolarSimulation.CreateSimulation;
using SmartSolar.Modules.SolarSimulation.GetSimulation;
using SmartSolar.Modules.SolarSimulation.Options;
using SmartSolar.Modules.SolarSimulation.SelectSimulation;
using SmartSolar.Infrastructure.Caching;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.Identity.Enums;
using SmartSolar.Modules.PreSurvey.ClaimSurveyRequest;
using SmartSolar.Modules.PreSurvey.CreateCustomerProfile;
using SmartSolar.Modules.PreSurvey.CreatePreSurvey;
using SmartSolar.Modules.PreSurvey.CreatePropertySite;
using SmartSolar.Modules.PreSurvey.Entities;
using SmartSolar.Modules.PreSurvey.Enums;
using SmartSolar.Modules.PreSurvey.GetMySurveyRequests;
using SmartSolar.Modules.PreSurvey.GetPendingSurveyRequests;
using SmartSolar.Modules.PreSurvey.GetPreSurveySurface;
using SmartSolar.Modules.PreSurvey.UpdatePreSurveySurface;
using SmartSolar.Modules.PreSurvey.GetSurveyRequestDetail;
using SmartSolar.Modules.PreSurvey.SubmitPreSurvey;
using SmartSolar.Modules.PreSurvey.UpdatePreSurvey;

namespace SmartSolar.Tests.TestSupport;

public sealed class PreSurveyTestContext : IAsyncDisposable
{
    private readonly SqliteConnection? _connection;
    private readonly string? _databaseFile;
    private readonly List<AppDbContext> _extraContexts = [];

    public PreSurveyTestContext() : this(databaseFile: null)
    {
    }

    private PreSurveyTestContext(string? databaseFile)
    {
        _databaseFile = databaseFile;
        _connection = new SqliteConnection(ConnectionString);
        _connection.Open();

        Db = new AppDbContext(OptionsFor(_connection));
        Db.Database.EnsureCreated();
        UnitOfWork = new PreSurveyUnitOfWork(Db);
    }

    /// <summary>Wraps an existing context (for example a disposable PostgreSQL test database); the caller owns its schema and lifetime.</summary>
    private PreSurveyTestContext(AppDbContext external)
    {
        Db = external;
        UnitOfWork = new PreSurveyUnitOfWork(Db);
    }

    public static PreSurveyTestContext ForExisting(AppDbContext db) => new(db);

    /// <summary>
    /// A temp-file database, so several independent connections can contend for the
    /// same rows; a shared in-memory connection serialises everything in one handle.
    /// </summary>
    public static PreSurveyTestContext CreateFileBacked()
        => new(Path.Combine(Path.GetTempPath(), $"smartsolar-presurvey-{Guid.NewGuid():N}.db"));

    private string ConnectionString => _databaseFile is null
        ? "Filename=:memory:"
        : $"Data Source={_databaseFile};Pooling=False;Default Timeout=30";

    private static DbContextOptions<AppDbContext> OptionsFor(SqliteConnection connection)
        => new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .ReplaceService<IModelCustomizer, SqliteCatalogModelCustomizer>()
            .Options;

    /// <summary>A unit of work on its own connection; only meaningful for file-backed contexts.</summary>
    public PreSurveyUnitOfWork CreateUnitOfWorkOnNewConnection()
    {
        if (_databaseFile is null)
        {
            throw new InvalidOperationException("Use CreateFileBacked() for multi-connection tests.");
        }

        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(ConnectionString)
            .ReplaceService<IModelCustomizer, SqliteCatalogModelCustomizer>()
            .Options);
        _extraContexts.Add(db);
        return new PreSurveyUnitOfWork(db);
    }

    public AppDbContext Db { get;}
    public PreSurveyUnitOfWork UnitOfWork { get;}

    public CreateCustomerProfileHandler CreateCustomerProfileHandler() => new(UnitOfWork);
    public CreatePropertySiteHandler CreatePropertySiteHandler() => new(UnitOfWork, new SmartSolar.Infrastructure.Persistence.AdministrativeUnits.AdministrativeCatalogStore(Db), TimeProvider.System);
    public CreatePreSurveyHandler CreatePreSurveyHandler() => new(UnitOfWork);
    public UpdatePreSurveyHandler UpdatePreSurveyHandler() => new(UnitOfWork);
    public SubmitPreSurveyHandler SubmitPreSurveyHandler() => new(UnitOfWork);
    public GetPendingSurveyRequestsHandler GetPendingSurveyRequestsHandler() => new(UnitOfWork);
    public ClaimSurveyRequestHandler ClaimSurveyRequestHandler() => new(UnitOfWork);
    public GetMySurveyRequestsHandler GetMySurveyRequestsHandler() => new(UnitOfWork);
    public GetSurveyRequestDetailHandler GetSurveyRequestDetailHandler() => new(UnitOfWork);
    public UpdatePreSurveySurfaceHandler UpdatePreSurveySurfaceHandler() => new(UnitOfWork);

    // ---------- Solar simulation ----------

    public FakePvEnergyEstimator PvEnergy { get; } = new();
    public FakeClimateContextProvider Climate { get; } = new();
    /// <summary>The shared cache of the regional baseline aggregates (separate from the provider fakes' own caches).</summary>
    public FakeCacheStore RegionalCache { get; } = new();
    private SmartSolar.Modules.SolarSimulation.Regional.RegionalBaselineRuntime? _regionalRuntime;
    /// <summary>One process-wide regional runtime per context (dataset, provider gates, in-flight computations).</summary>
    public SmartSolar.Modules.SolarSimulation.Regional.RegionalBaselineRuntime RegionalRuntime
        => _regionalRuntime ??= RegionalTestSupport.Runtime(SimulationOptions.RegionalBaseline);
    /// <summary>Optional durable PVGIS dataset store of the regional provider (null: none, as before).</summary>
    public SmartSolar.Modules.SolarSimulation.Energy.IPvgisDatasetStore? PvgisDatasets { get; set; }
    public SmartSolar.Modules.SolarSimulation.Regional.RegionalSolarBaselineProvider RegionalProvider
        => RegionalTestSupport.Provider(PvEnergy, Climate, RegionalCache, RegionalRuntime, Time, PvgisDatasets);
    public SolarSimulationOptions SimulationOptions { get; } = new() { RegionalBaseline = new() { SampleRecoveryDelayMilliseconds = 1 } };
    public SimulationSingleFlight SingleFlight { get; } = new();

    /// <summary>Controllable clock for simulation results (cache expiry, selection time).</summary>
    public FixedTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    private FakeDistributedCache? _distributedCache;

    /// <summary>In-memory distributed cache behind the simulation result cache (expiry follows <see cref="Time"/>; outage switch).</summary>
    public FakeDistributedCache DistributedCache => _distributedCache ??= new FakeDistributedCache(Time);

    /// <summary>Snapshot store (disabled unless a test enables it).</summary>
    public FakeSimulationSnapshotStore Snapshots { get; } = new();

    public DistributedSimulationResultCache SimulationCache
        => new(DistributedCache, SimulationOptions, Time, NullLogger<DistributedSimulationResultCache>.Instance);

    public SolarSimulationUnitOfWork SimulationUnitOfWork => new(Db);

    public CreateSimulationHandler CreateSimulationHandler() => NewCreateSimulationHandler(Db);

    /// <summary>A create handler on its own connection (file-backed contexts only), sharing fakes and single-flight.</summary>
    public CreateSimulationHandler CreateSimulationHandlerOnNewConnection()
    {
        if (_databaseFile is null)
        {
            throw new InvalidOperationException("Use CreateFileBacked() for multi-connection tests.");
        }

        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(ConnectionString)
            .ReplaceService<IModelCustomizer, SqliteCatalogModelCustomizer>()
            .Options);
        _extraContexts.Add(db);
        return NewCreateSimulationHandler(db);
    }

    private CreateSimulationHandler NewCreateSimulationHandler(AppDbContext db) => new(
        new SolarSimulationUnitOfWork(db),
        new CatalogUnitOfWork(db),
        PvEnergy,
        Climate,
        RegionalProvider,
        SimulationOptions,
        SingleFlight,
        SimulationCache,
        Time,
        NullLogger<CreateSimulationHandler>.Instance);

    public GetSimulationHandler GetSimulationHandler()
        => new(SimulationUnitOfWork, SimulationCache, Snapshots, NullLogger<GetSimulationHandler>.Instance);
    public ListSimulationsHandler ListSimulationsHandler() => new(SimulationUnitOfWork, SimulationCache);
    public SelectSimulationHandler SelectSimulationHandler()
        => new(SimulationUnitOfWork, SimulationCache, Snapshots, SimulationOptions, Time, NullLogger<SelectSimulationHandler>.Instance);

    /// <summary>Explicitly selects a cached simulation as its owner (creating one no longer selects it).</summary>
    public Task<SelectSimulationResult> SelectSimulationAsync(Guid userId, Guid preSurveyId, Guid simulationId, int geometryVersion = 1)
        => SelectSimulationHandler().HandleAsync(new SelectSimulationCommand(userId, preSurveyId, simulationId, geometryVersion), CancellationToken.None);

    public static Product NewPanelProduct(
        string sku = "PNL-550",
        decimal? ratedPowerW = 550m,
        decimal? widthMm = 1134m,
        decimal? heightMm = 2278m,
        string productType = ProductTypes.SolarPanel,
        ProductStatus status = ProductStatus.Active,
        string? spec = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new Product
        {
            Id = Guid.NewGuid(), Sku = sku, ProductType = productType, Name = "Mono 550", Brand = "Jinko", Model = "Tiger Neo",
            Unit = "PCS", UnitPrice = 2_500_000m, Currency = "VND", RatedPowerW = ratedPowerW, WidthMm = widthMm, HeightMm = heightMm,
            Spec = spec, Status = status, CreatedAt = now, UpdatedAt = now
        };
    }

    public Task<Product> SeedPanelProductAsync(
        string sku = "PNL-550", decimal? ratedPowerW = 550m, decimal? widthMm = 1134m, decimal? heightMm = 2278m,
        string productType = ProductTypes.SolarPanel, ProductStatus status = ProductStatus.Active, string? spec = null)
        => SeedAsync(NewPanelProduct(sku, ratedPowerW, widthMm, heightMm, productType, status, spec));

    /// <summary>Draft with a saved 12 x 8 m surface (tilt 15, south) and the given obstacles; geometry version 1.</summary>
    public async Task<(UserAccount User, Modules.PreSurvey.Entities.PreSurvey PreSurvey)> SeedDraftWithSurfaceAsync(
        IReadOnlyList<SurfaceObstacle>? obstacles = null,
        decimal length = 12m,
        decimal width = 8m,
        decimal tilt = 15m,
        decimal azimuth = 180m,
        bool withCoordinates = true)
    {
        var user = await SeedUserAsync();
        var customer = await SeedCustomerAsync(user.Id);
        var site = NewPropertySite(customer.Id);
        if (!withCoordinates)
        {
            site.Latitude = null;
            site.Longitude = null;
        }
        await SeedAsync(site);
        var preSurvey = NewPreSurvey(site.Id);
        preSurvey.SurfaceLengthM = length;
        preSurvey.SurfaceWidthM = width;
        preSurvey.TiltDegree = tilt;
        preSurvey.AzimuthDegree = azimuth;
        preSurvey.Obstacles = SurfaceObstacleSerializer.Serialize(obstacles ?? []);
        preSurvey.GeometryVersion = 1;
        preSurvey.Revision = 1;
        await SeedAsync(preSurvey);
        return (user, preSurvey);
    }
    public GetPreSurveySurfaceHandler GetPreSurveySurfaceHandler() => new(UnitOfWork);

    public static UserAccount NewUser(
        string fullName = "Tran Hoai Khoi test",
        string? email = null,
        string? phone = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new UserAccount
        {
            Id = Guid.NewGuid(),
            Email = email ?? $"user-{Guid.NewGuid():N}@test.com",
            FullName = fullName,
            Phone = phone,
            Status = UserStatus.Active,
            EmailVerifiedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public static Customer NewCustomer(Guid userId) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        Note = "Existing customer"
    };

    public static PropertySite NewPropertySite(
        Guid customerId,
        string name = "Main Rooftop",
        string province = "Ho Chi Minh",
        string? district = "District 1",
        InstallationSurfaceType? installationSurfaceType = InstallationSurfaceType.Rooftop) => new()
    {
        Id = Guid.NewGuid(),
        CustomerId = customerId,
        Name = name,
        Province = province,
        District = district,
        Ward = "Ben Nghe",
        StreetLine = "1 Le Loi",
        Latitude = 10.776889m,
        Longitude = 106.700806m,
        InstallationSurfaceType = installationSurfaceType,
        SurfaceMaterial = "Concrete"
    };

    /// <summary>Every technical field is filled unless <paramref name="complete"/> is false.</summary>
    public static Modules.PreSurvey.Entities.PreSurvey NewPreSurvey(
        Guid propertyId,
        PreSurveyStatus status = PreSurveyStatus.Draft,
        bool complete = true)
    {
        var createdAt = DateTimeOffset.UtcNow.AddDays(-1);
        return new Modules.PreSurvey.Entities.PreSurvey
        {
            Id = Guid.NewGuid(),
            PropertyId = propertyId,
            TotalAreaM2 = complete ? 120m : null,
            UsableAreaM2 = complete ? 90m : null,
            TiltDegree = complete ? 15m : null,
            AzimuthDegree = complete ? 180m : null,
            HasObstruction = complete ? false : null,
            Status = status,
            CreatedAt = createdAt,
            UpdatedAt = createdAt
        };
    }

    public static SurveyRequest NewSurveyRequest(
        Guid preSurveyId,
        SurveyRequestStatus status = SurveyRequestStatus.Pending,
        Guid? assignedSaleId = null,
        DateTimeOffset? submittedAt = null,
        DateTimeOffset? assignedAt = null,
        Guid? propertySiteId = null) => new()
    {
        Id = Guid.NewGuid(),
        PreSurveyId = preSurveyId,
        PropertySiteId = propertySiteId ?? throw new ArgumentNullException(nameof(propertySiteId), "A survey request always names its property site."),
        Source = SurveyRequestSources.PreSurvey,
        AssignedSaleId = assignedSaleId,
        Status = status,
        SubmittedAt = submittedAt ?? DateTimeOffset.UtcNow,
        AssignedAt = assignedAt
    };

    public Task<UserAccount> SeedUserAsync(
        string fullName = "Tran Hoai Khoi test",
        string? email = null,
        string? phone = null)
        => SeedAsync(NewUser(fullName, email, phone));

    public Task<UserAccount> SeedSalesUserAsync(string fullName = "Sales User")
        => SeedUserAsync(fullName);

    public Task<Customer> SeedCustomerAsync(Guid userId)
        => SeedAsync(NewCustomer(userId));

    public Task<PropertySite> SeedPropertySiteAsync(
        Guid customerId,
        string name = "Main Rooftop",
        string province = "Ho Chi Minh",
        string? district = "District 1",
        InstallationSurfaceType? installationSurfaceType = InstallationSurfaceType.Rooftop)
        => SeedAsync(NewPropertySite(customerId, name, province, district, installationSurfaceType));

    public Task<Modules.PreSurvey.Entities.PreSurvey> SeedPreSurveyAsync(
        Guid propertyId,
        PreSurveyStatus status = PreSurveyStatus.Draft,
        bool complete = true)
        => SeedAsync(NewPreSurvey(propertyId, status, complete));

    public Task<SurveyRequest> SeedSurveyRequestAsync(
        Guid preSurveyId,
        SurveyRequestStatus status = SurveyRequestStatus.Pending,
        Guid? assignedSaleId = null,
        DateTimeOffset? submittedAt = null,
        DateTimeOffset? assignedAt = null)
        => SeedAsync(NewSurveyRequest(preSurveyId, status, assignedSaleId, submittedAt, assignedAt,
            Db.PreSurveys.AsNoTracking().Where(p => p.Id == preSurveyId).Select(p => p.PropertyId).Single()));

    /// <summary>Seeds the full Customer → PropertySite → submitted PreSurvey chain that a survey request hangs off.</summary>
    public async Task<Modules.PreSurvey.Entities.PreSurvey> SeedSubmittedPreSurveyAsync(
        string customerName = "Customer",
        string propertyName = "Main Rooftop",
        string province = "Ho Chi Minh",
        string? district = "District 1")
    {
        var user = await SeedUserAsync(customerName);
        var customer = await SeedCustomerAsync(user.Id);
        var site = await SeedPropertySiteAsync(customer.Id, propertyName, province, district);
        return await SeedPreSurveyAsync(site.Id, PreSurveyStatus.Submitted);
    }

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        Db.Add(entity);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return entity;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var extra in _extraContexts)
        {
            await extra.DisposeAsync();
        }

        await Db.DisposeAsync();
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        if (_databaseFile is not null)
        {
            File.Delete(_databaseFile);
        }
    }
}
