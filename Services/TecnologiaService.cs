using PortafolioApi.DTOs.Tecnologias;
using PortafolioApi.Mappers;
using PortafolioApi.Repositories;

namespace PortafolioApi.Services;

public class TecnologiaService : ITecnologiaService
{
    private readonly ITecnologiaRepository _repository;
    private readonly IPortfolioCacheService _cache;

    public TecnologiaService(ITecnologiaRepository repository, IPortfolioCacheService cache)
    {
        _repository = repository;
        _cache = cache;
    }

    public Task<List<TecnologiaResponseDto>> GetAllAsync()
    {
        return _cache.GetOrCreateAsync(PortfolioCacheKeys.Tecnologias, async () =>
        {
            var items = await _repository.GetAllAsync();
            return items.Select(TecnologiaMapper.ToDto).ToList();
        });
    }

    public async Task<TecnologiaResponseDto?> GetByIdAsync(long id)
    {
        var entity = await _repository.GetByIdAsync(id);
        return entity is null ? null : TecnologiaMapper.ToDto(entity);
    }

    public async Task<TecnologiaResponseDto> CreateAsync(TecnologiaCreateDto dto)
    {
        var entity = TecnologiaMapper.ToEntity(dto);
        var created = await _repository.CreateAsync(entity);
        _cache.InvalidateAll();
        return TecnologiaMapper.ToDto(created);
    }

    public async Task<bool> UpdateAsync(long id, TecnologiaUpdateDto dto)
    {
        var entity = await _repository.GetByIdAsync(id);
        if (entity is null) return false;

        TecnologiaMapper.UpdateEntity(entity, dto);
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