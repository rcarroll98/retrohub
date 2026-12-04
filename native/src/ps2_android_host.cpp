// RetroHub imports games/resources into private filesystem paths. These
// optional standalone-frontend services must fail explicitly until a SAF and
// haptics frontend is installed; ordinary POSIX file access remains in core.
#include <cerrno>
#include <string>
#include <vector>

namespace FileSystem {
int OpenFDFileContent(const char*) { errno = ENOTSUP; return -1; }
bool CreateFileViaJava(const char*) { errno = ENOTSUP; return false; }
bool CreateDirectoryViaJava(const char*) { errno = ENOTSUP; return false; }
std::vector<std::string> FindContentChdSiblings(const char*) { return {}; }
}
namespace Common {
bool PlaySoundAsync(const char*) { return false; }
}
namespace Native {
void onPadRumble(int, int, int) { /* No Android vibration frontend yet. */ }
}
