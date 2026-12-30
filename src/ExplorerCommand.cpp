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

extern "C" IMAGE_DOS_HEADER __ImageBase;

namespace {
using Microsoft::WRL::ComPtr;
struct __declspec(uuid("C7E8CE16-893E-4E40-A94F-BBF7598F0551")) Zip;
struct __declspec(uuid("9EC4F63A-6D4E-4686-8F76-0EA6CDDF01CF")) Seven;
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
HRESULT make(bool zip, REFIID iid, void** result) {
    if (!result) return E_POINTER;
    *result = nullptr;
    T* object = new(std::nothrow) T(zip);
    if (!object) return E_OUTOFMEMORY;
    HRESULT hr = object->QueryInterface(iid, result);
    object->Release();
    return hr;
}

HRESULT selection(IShellItemArray* items, std::wstring& path, bool& folder) {
    DWORD count = 0;
    if (!items || FAILED(items->GetCount(&count)) || count != 1) return E_INVALIDARG;
    ComPtr<IShellItem> item;
    HRESULT hr = items->GetItemAt(0, &item);
    if (FAILED(hr)) return hr;
    SFGAOF flags = 0;
    hr = item->GetAttributes(SFGAO_FOLDER | SFGAO_FILESYSTEM, &flags);
    if (FAILED(hr) || !(flags & SFGAO_FILESYSTEM)) return E_INVALIDARG;
    folder = (flags & SFGAO_FOLDER) != 0;
    PWSTR raw = nullptr;
    hr = item->GetDisplayName(SIGDN_FILESYSPATH, &raw);
    std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> memory(raw, CoTaskMemFree);
    if (FAILED(hr) || !raw || !*raw) return E_INVALIDARG;
    path.assign(raw);
    if (path.back() == L'\\' || path.find(L'"') != std::wstring::npos) return E_INVALIDARG;
    return S_OK;
}

class Command final : public ComObject<Command, IExplorerCommand> {
    const bool zip;
public:
    explicit Command(bool isZip) : zip(isZip) {}
    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray* items, PWSTR* title) override try {
        if (!title) return E_POINTER;
        *title = nullptr;
        std::wstring path;
        bool folder;
        HRESULT hr = selection(items, path, folder);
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
        label += zip ? L".zip’으로 압축" : L".7z’로 압축";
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
        *id = zip ? __uuidof(Zip) : __uuidof(Seven);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override {
        if (!state) return E_POINTER;
        DWORD count = 0;
        *state = items && SUCCEEDED(items->GetCount(&count)) && count == 1 ? ECS_ENABLED : ECS_HIDDEN;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* items, IBindCtx*) override try {
        std::wstring source;
        bool folder;
        HRESULT hr = selection(items, source, folder);
        if (FAILED(hr)) return hr;
        std::wstring exe(32768, L'\0');
        DWORD n = GetModuleFileNameW(reinterpret_cast<HMODULE>(&__ImageBase), exe.data(), static_cast<DWORD>(exe.size()));
        if (!n || n >= exe.size()) return E_FAIL;
        exe.resize(n);
        const auto separator = exe.find_last_of(L'\\');
        if (separator == std::wstring::npos) return E_FAIL;
        exe.resize(separator + 1);
        const auto directory = exe;
        exe += L"MoaZip.exe";
        std::wstring args = L"\"" + exe + L"\" --explorer " + (zip ? L"zip" : L"7z") + L" \"" + source + L"\"";
        STARTUPINFOW startup{};
        startup.cb = sizeof(startup);
        PROCESS_INFORMATION process{};
        if (!CreateProcessW(exe.c_str(), args.data(), nullptr, nullptr, FALSE, 0, nullptr,
                            directory.c_str(), &startup, &process)) return HRESULT_FROM_WIN32(GetLastError());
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
    const bool zip;
public:
    explicit Factory(bool isZip) : zip(isZip) {}
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID iid, void** result) override {
        if (outer) return CLASS_E_NOAGGREGATION;
        return make<Command>(zip, iid, result);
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
    if (cls != __uuidof(Zip) && cls != __uuidof(Seven)) return CLASS_E_CLASSNOTAVAILABLE;
    return make<Factory>(cls == __uuidof(Zip), iid, result);
}
