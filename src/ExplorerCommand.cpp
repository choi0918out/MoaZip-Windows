// A small native Explorer command. Only the main application reads settings,
// checks for collisions and writes archives. Do not probe the disk in GetTitle.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <wrl/client.h>
#include <new>
#include <string>
#include <memory>
#include <vector>

extern "C" IMAGE_DOS_HEADER __ImageBase;

namespace {
using Microsoft::WRL::ComPtr;
struct __declspec(uuid("C7E8CE16-893E-4E40-A94F-BBF7598F0551")) Zip;
struct __declspec(uuid("9EC4F63A-6D4E-4686-8F76-0EA6CDDF01CF")) Seven;
struct __declspec(uuid("9E284CBA-73DE-48CD-BB58-A5088B6A8217")) EachZip;
struct __declspec(uuid("C4EF53A8-EB27-4A56-9C59-91D7C682A47C")) EachSeven;
struct __declspec(uuid("9292B3F5-E994-4382-90E7-DDE592989265")) EachFolder;
LONG objects = 0;

template<class Derived, class Interface>
class ComObject : public Interface {
    LONG references = 1;
protected:
    ComObject() { InterlockedIncrement(&objects); }
    ~ComObject() { InterlockedDecrement(&objects); }
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** result) override {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (iid != IID_IUnknown && iid != __uuidof(Interface)) return E_NOINTERFACE;
        *result = static_cast<Interface*>(this);
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&references); }
    ULONG STDMETHODCALLTYPE Release() override {
        LONG remaining = InterlockedDecrement(&references);
        if (!remaining) delete static_cast<Derived*>(this);
        return remaining;
    }
};

template<class T>
HRESULT make(REFCLSID cls, REFIID iid, void** result) {
    if (!result) return E_POINTER;
    *result = nullptr;
    T* object = new(std::nothrow) T(cls);
    if (!object) return E_OUTOFMEMORY;
    HRESULT hr = object->QueryInterface(iid, result);
    object->Release();
    return hr;
}

HRESULT selection(IShellItemArray* items, DWORD index, std::wstring& path, bool& folder) {
    ComPtr<IShellItem> item;
    HRESULT hr = items->GetItemAt(index, &item);
    if (FAILED(hr)) return hr;
    SFGAOF flags = 0;
    hr = item->GetAttributes(SFGAO_FOLDER | SFGAO_FILESYSTEM | SFGAO_STREAM, &flags);
    if (FAILED(hr) || !(flags & SFGAO_FILESYSTEM)) return E_INVALIDARG;
    folder = (flags & SFGAO_FOLDER) != 0 && !(flags & SFGAO_STREAM);
    PWSTR raw = nullptr;
    hr = item->GetDisplayName(SIGDN_FILESYSPATH, &raw);
    std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> memory(raw, CoTaskMemFree);
    if (FAILED(hr) || !raw || !*raw) return E_INVALIDARG;
    path.assign(raw);
    if (path.back() == L'\\' || path.find(L'"') != std::wstring::npos) return E_INVALIDARG;
    return S_OK;
}

// Explorer can ignore AppliesTo on a multiple selection. Only offer extraction
// when every selected name is supported. Use shell metadata, never open a file.
bool archiveName(const std::wstring& path) {
    static const wchar_t* const extensions[] = {
        L".zip", L".zst", L".zstd", L".tzst", L".lz4", L".7z", L".7z.001", L".rar", L".tar",
        L".gz", L".tgz", L".bz2", L".xz", L".cab", L".iso", L".jar", L".zipx", L".apk", L".epub"
    };
    for (auto suffix : extensions) {
        const auto length = wcslen(suffix);
        if (path.size() >= length && _wcsicmp(path.c_str()+path.size()-length, suffix) == 0) return true;
    }
    return false;
}

// Pass a UTF-16 list through a single inherited, unnamed mapping. Long selections
// never need a temporary path list or multiple launches to fit a command line.
struct SelectionMapping {
    HANDLE handle = nullptr;
    std::vector<BYTE> storage;
    LPPROC_THREAD_ATTRIBUTE_LIST attributes = nullptr;
    ~SelectionMapping() {
        if (attributes) DeleteProcThreadAttributeList(attributes);
        if (handle) CloseHandle(handle);
    }
    HRESULT prepare(IShellItemArray* items, DWORD count, STARTUPINFOEXW& startup, std::wstring& args) {
        std::wstring data, path;
        for (DWORD i = 0; i < count; ++i) {
            bool folder;
            HRESULT hr = selection(items, i, path, folder);
            if (FAILED(hr)) return hr;
            if (data.size() + path.size() + 1 > 16 * 1024 * 1024) return HRESULT_FROM_WIN32(ERROR_BUFFER_OVERFLOW);
            data += path;
            data += L'\0';
        }
        const DWORD bytes = static_cast<DWORD>(data.size() * sizeof(wchar_t));
        SECURITY_ATTRIBUTES sa{sizeof(SECURITY_ATTRIBUTES), nullptr, TRUE};
        handle = CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE, 0, bytes, nullptr);
        if (!handle) return HRESULT_FROM_WIN32(GetLastError());
        void* view = MapViewOfFile(handle, FILE_MAP_WRITE, 0, 0, bytes);
        if (!view) return HRESULT_FROM_WIN32(GetLastError());
        memcpy(view, data.data(), bytes);
        UnmapViewOfFile(view);
        SIZE_T size = 0;
        InitializeProcThreadAttributeList(nullptr, 1, 0, &size);
        if (!size) return E_FAIL;
        storage.resize(size);
        auto list = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(storage.data());
        if (!InitializeProcThreadAttributeList(list, 1, 0, &size)) return HRESULT_FROM_WIN32(GetLastError());
        attributes = list;
        if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, &handle, sizeof(handle),
                                       nullptr, nullptr)) return HRESULT_FROM_WIN32(GetLastError());
        startup.StartupInfo.cb = sizeof(startup);
        startup.lpAttributeList = list;
        args += L" --selection " + std::to_wstring(reinterpret_cast<ULONG_PTR>(handle)) + L" " + std::to_wstring(bytes);
        return S_OK;
    }
};

class Command final : public ComObject<Command, IExplorerCommand> {
    const CLSID cls;
public:
    explicit Command(REFCLSID id) : cls(id) {}
    bool multiple() const { return cls != __uuidof(Zip) && cls != __uuidof(Seven); }
    bool validCount(IShellItemArray* items, DWORD& count) const {
        return items && SUCCEEDED(items->GetCount(&count)) && (multiple() ? count > 1 : count == 1);
    }
    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray* items, PWSTR* title) override try {
        if (!title) return E_POINTER;
        *title = nullptr;
        if (multiple()) {
            const wchar_t* name = cls == __uuidof(EachZip) ? L"각각 ZIP으로 압축" :
                                  cls == __uuidof(EachSeven) ? L"각각 7Z로 압축" : L"각각 파일명 폴더에 풀기";
            return SHStrDupW(name, title);
        }
        DWORD count = 0;
        if (!validCount(items, count)) return E_INVALIDARG;
        std::wstring path;
        bool folder;
        HRESULT hr = selection(items, 0, path, folder);
        if (FAILED(hr)) return hr;
        auto stem = path.substr(path.find_last_of(L'\\') + 1);
        const auto dot = stem.find_last_of(L'.');
        if (!folder && dot != std::wstring::npos && dot != 0) stem.resize(dot);
        // A literal ampersand must not become a menu accelerator.
        std::wstring label = L"‘";
        for (wchar_t c : stem) {
            if (c == L'&') label += L'&';
            label += c;
        }
        label += cls == __uuidof(Zip) ? L".zip’으로 압축" : L".7z’로 압축";
        return SHStrDupW(label.c_str(), title);
    } catch (...) { return E_OUTOFMEMORY; }

    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, PWSTR* icon) override {
        if (icon) *icon = nullptr;
        return E_NOTIMPL; // Icon is provided by the verb registration.
    }
    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, PWSTR* tip) override {
        return tip ? SHStrDupW(L"같은 이름이 있으면 번호를 붙여 저장합니다.", tip) : E_POINTER;
    }
    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* id) override {
        if (!id) return E_POINTER;
        *id = cls;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override try {
        if (!state) return E_POINTER;
        *state = ECS_HIDDEN;
        DWORD count = 0;
        if (!validCount(items, count)) return S_OK;
        if (multiple()) {
            bool archives = true;
            std::wstring path;
            for (DWORD i = 0; i < count; ++i) {
                bool folder;
                if (FAILED(selection(items, i, path, folder))) return S_OK;
                if (folder || !archiveName(path)) { archives = false; break; }
            }
            if (archives != (cls == __uuidof(EachFolder))) return S_OK;
        }
        *state = ECS_ENABLED;
        return S_OK;
    } catch (...) { return E_OUTOFMEMORY; }
    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* items, IBindCtx*) override try {
        DWORD count = 0;
        if (!validCount(items, count)) return E_INVALIDARG;
        std::wstring exe(32768, L'\0');
        DWORD n = GetModuleFileNameW(reinterpret_cast<HMODULE>(&__ImageBase), exe.data(), static_cast<DWORD>(exe.size()));
        if (!n || n >= exe.size()) return E_FAIL;
        exe.resize(n);
        const auto separator = exe.find_last_of(L'\\');
        if (separator == std::wstring::npos) return E_FAIL;
        exe.resize(separator + 1);
        const auto directory = exe;
        exe += L"MoaZip.exe";
        std::wstring args = L"\"" + exe + L"\" --explorer ";
        STARTUPINFOEXW startup{};
        startup.StartupInfo.cb = sizeof(STARTUPINFOW);
        SelectionMapping mapping;
        if (multiple()) {
            args += cls == __uuidof(EachZip) ? L"eachzip" : cls == __uuidof(EachSeven) ? L"each7z" : L"eachfolder";
            HRESULT hr = mapping.prepare(items, count, startup, args);
            if (FAILED(hr)) return hr;
        } else {
            std::wstring source;
            bool folder;
            HRESULT hr = selection(items, 0, source, folder);
            if (FAILED(hr)) return hr;
            args += cls == __uuidof(Zip) ? L"zip" : L"7z";
            args += L" \"" + source + L"\"";
        }
        PROCESS_INFORMATION process{};
        if (!CreateProcessW(exe.c_str(), args.data(), nullptr, nullptr, multiple(),
                            multiple() ? EXTENDED_STARTUPINFO_PRESENT : 0, nullptr,
                            directory.c_str(), &startup.StartupInfo, &process)) return HRESULT_FROM_WIN32(GetLastError());
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
        return S_OK;
    } catch (...) { return E_OUTOFMEMORY; }

    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* flags) override {
        if (!flags) return E_POINTER;
        *flags = ECF_DEFAULT;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** commands) override {
        if (commands) *commands = nullptr;
        return E_NOTIMPL;
    }
};

class Factory final : public ComObject<Factory, IClassFactory> {
    const CLSID cls;
public:
    explicit Factory(REFCLSID id) : cls(id) {}
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID iid, void** result) override {
        if (outer) return CLASS_E_NOAGGREGATION;
        return make<Command>(cls, iid, result);
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override {
        if (lock) InterlockedIncrement(&objects);
        else InterlockedDecrement(&objects);
        return S_OK;
    }
};
}

STDAPI DllCanUnloadNow() {
    return InterlockedCompareExchange(&objects, 0, 0) == 0 ? S_OK : S_FALSE;
}
STDAPI DllGetClassObject(REFCLSID cls, REFIID iid, void** result) {
    if (cls != __uuidof(Zip) && cls != __uuidof(Seven) && cls != __uuidof(EachZip) &&
        cls != __uuidof(EachSeven) && cls != __uuidof(EachFolder)) return CLASS_E_CLASSNOTAVAILABLE;
    return make<Factory>(cls, iid, result);
}
