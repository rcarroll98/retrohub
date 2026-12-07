#include "file_access.h"

#include <algorithm>
#include <cstdio>
#include <filesystem>
#include <limits>
#include <memory>
#include <string>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

namespace fs = std::filesystem;

struct retro_vfs_file_handle {
    std::FILE* file;
    std::string path;
};
struct retro_vfs_dir_handle {
    fs::directory_iterator next;
    std::string name;
    bool directory{};
    bool includeHidden{};
};

namespace {
fs::path Utf8Path(const char* path)
{
    return fs::path(reinterpret_cast<const char8_t*>(path));
}

retro_vfs_file_handle* Open(const char* path, unsigned mode, unsigned)
{
    if (!path || !*path) return nullptr;
    const char* flags = mode & RETRO_VFS_FILE_ACCESS_UPDATE_EXISTING ? "r+b" :
        mode == RETRO_VFS_FILE_ACCESS_WRITE ? "wb" : mode == RETRO_VFS_FILE_ACCESS_READ_WRITE ? "w+b" : "rb";
#ifdef _WIN32
    auto file = _wfopen(Utf8Path(path).c_str(), fs::path(flags).c_str());
#else
    auto file = std::fopen(path, flags);
#endif
    return file ? new retro_vfs_file_handle{file, path} : nullptr;
}

int Close(retro_vfs_file_handle* handle)
{
    if (!handle) return -1;
    auto result = std::fclose(handle->file);
    delete handle;
    return result == 0 ? 0 : -1;
}

int64_t Tell(retro_vfs_file_handle* handle)
{
#ifdef _WIN32
    return handle ? _ftelli64(handle->file) : -1;
#else
    return handle ? ftello(handle->file) : -1;
#endif
}

int64_t Seek(retro_vfs_file_handle* handle, int64_t offset, int position)
{
    if (!handle) return -1;
    const auto origin = position == RETRO_VFS_SEEK_POSITION_START ? SEEK_SET :
        position == RETRO_VFS_SEEK_POSITION_CURRENT ? SEEK_CUR : SEEK_END;
#ifdef _WIN32
    auto result = _fseeki64(handle->file, offset, origin);
#else
    auto result = fseeko(handle->file, offset, origin);
#endif
    return result == 0 ? Tell(handle) : -1;
}

int64_t Size(retro_vfs_file_handle* handle)
{
    auto current = Tell(handle);
    if (current < 0) return -1;
    auto end = Seek(handle, 0, RETRO_VFS_SEEK_POSITION_END);
    return Seek(handle, current, RETRO_VFS_SEEK_POSITION_START) < 0 ? -1 : end;
}

int64_t Read(retro_vfs_file_handle* handle, void* data, uint64_t size)
{
    if (!handle || size > std::numeric_limits<size_t>::max()) return -1;
    auto count = std::fread(data, 1, static_cast<size_t>(size), handle->file);
    return std::ferror(handle->file) ? -1 : static_cast<int64_t>(count);
}

int64_t Write(retro_vfs_file_handle* handle, const void* data, uint64_t size)
{
    if (!handle || size > std::numeric_limits<size_t>::max()) return -1;
    auto count = std::fwrite(data, 1, static_cast<size_t>(size), handle->file);
    return std::ferror(handle->file) ? -1 : static_cast<int64_t>(count);
}

int64_t Truncate(retro_vfs_file_handle* handle, int64_t length)
{
    if (!handle || length < 0 || std::fflush(handle->file) != 0) return -1;
#ifdef _WIN32
    return _chsize_s(_fileno(handle->file), length) == 0 ? length : -1;
#else
    return ftruncate(fileno(handle->file), length) == 0 ? length : -1;
#endif
}

template <class SizeType> int Stat(const char* path, SizeType* size)
{
    if (!path) return 0;
    std::error_code error;
    auto file = Utf8Path(path);
    auto status = fs::status(file, error);
    if (error || !fs::exists(status)) return 0;
    if (fs::is_directory(status)) {
        if (size) *size = 0;
        return RETRO_VFS_STAT_IS_VALID | RETRO_VFS_STAT_IS_DIRECTORY;
    }
    if (size) {
        auto length = fs::file_size(file, error);
        *size = error ? 0 : static_cast<SizeType>(std::min<uintmax_t>(length, std::numeric_limits<SizeType>::max()));
    }
    return RETRO_VFS_STAT_IS_VALID;
}

retro_vfs_dir_handle* OpenDirectory(const char* path, bool includeHidden)
{
    if (!path) return nullptr;
    std::error_code error;
    fs::directory_iterator directory(Utf8Path(path), error);
    if (error) return nullptr;
    return new retro_vfs_dir_handle{std::move(directory), {}, false, includeHidden};
}

bool NextEntry(retro_vfs_dir_handle* handle)
{
    if (!handle) return false;
    while (handle->next != fs::directory_iterator{}) {
        std::error_code error;
        const auto entry = *handle->next;
        handle->next.increment(error);
        auto name = entry.path().filename().u8string();
        if (!handle->includeHidden && !name.empty() && name.front() == u8'.') continue;
        handle->name.assign(reinterpret_cast<const char*>(name.data()), name.size());
        handle->directory = entry.is_directory(error);
        return true;
    }
    return false;
}

retro_vfs_interface Files()
{
    retro_vfs_interface result{};
    result.get_path = [](retro_vfs_file_handle* h) -> const char* { return h ? h->path.c_str() : nullptr; };
    result.open = Open;
    result.close = Close;
    result.size = Size;
    result.tell = Tell;
    result.seek = Seek;
    result.read = Read;
    result.write = Write;
    result.flush = [](retro_vfs_file_handle* h) { return h && std::fflush(h->file) == 0 ? 0 : -1; };
    result.remove = [](const char* path) {
        std::error_code error;
        return path && fs::remove(Utf8Path(path), error) ? 0 : -1;
    };
    result.rename = [](const char* from, const char* to) {
        if (!from || !to) return -1;
        std::error_code error;
        fs::rename(Utf8Path(from), Utf8Path(to), error);
        return error ? -1 : 0;
    };
    result.truncate = Truncate;
    result.stat = Stat<int32_t>;
    result.mkdir = [](const char* path) {
        if (!path) return -1;
        std::error_code error;
        bool created = fs::create_directory(Utf8Path(path), error);
        return error ? -1 : created ? 0 : -2;
    };
    result.opendir = OpenDirectory;
    result.readdir = NextEntry;
    result.dirent_get_name = [](retro_vfs_dir_handle* h) -> const char* { return h ? h->name.c_str() : nullptr; };
    result.dirent_is_dir = [](retro_vfs_dir_handle* h) { return h && h->directory; };
    result.closedir = [](retro_vfs_dir_handle* h) { if (!h) return -1; delete h; return 0; };
    result.stat_64 = Stat<int64_t>;
    return result;
}
}

bool RetroHubFileInterface(retro_vfs_interface_info& info)
{
    if (info.required_interface_version > 4) return false;
    static auto files = Files();
    info.iface = &files;
    return true;
}
