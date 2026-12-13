using PortafolioApi.DTOs.DatosPersonales;
using PortafolioApi.Mappers;
using PortafolioApi.Repositories;

namespace PortafolioApi.Services;

public class DatosPersonalesService : IDatosPersonalesService
{
    private readonly IDatosPersonalesRepository _repository;
    private readonly IPortfolioCacheService _cache;

    public DatosPersonalesService(IDatosPersonalesRepository repository, IPortfolioCacheService cache)
    {
        _repository = repository;
        _cache = cache;
    }

    public Task<List<DatosPersonalesResponseDto>> GetAllAsync()
    {
        return _cache.GetOrCreateAsync(PortfolioCacheKeys.DatosPersonales, async () =>
        {
            var items = await _repository.GetAllAsync();
            return items.Select(DatosPersonalesMapper.ToDto).ToList();
        });
    }

    public async Task<DatosPersonalesResponseDto?> GetByIdAsync(long id)
    {
        var entity = await _repository.GetByIdAsync(id);
        return entity is null ? null : DatosPersonalesMapper.ToDto(entity);
    }

    public async Task<DatosPersonalesResponseDto> CreateAsync(DatosPersonalesCreateDto dto)
    {
        var entity = DatosPersonalesMapper.ToEntity(dto);
        var created = await _repository.CreateAsync(entity);
        _cache.InvalidateAll();
        return DatosPersonalesMapper.ToDto(created);
    }

    public async Task<bool> UpdateAsync(long id, DatosPersonalesUpdateDto dto)
    {
        var entity = await _repository.GetByIdAsync(id);
        if (entity is null) return false;

        DatosPersonalesMapper.UpdateEntity(entity, dto);
        entity.UpdatedAt = DateTime.Now;

        await _repository.UpdateAsync(entity);
        _cache.InvalidateAll();
        return true;
    }

    public async Task<bool> DeleteAsync(long id)
    {
        var entity = await _repository.GetByIdAsync(id);
        if (entity is null) return false;

        await _repository.DeleteAsync(entity);
        _cache.InvalidateAll();
        return true;
    }
}