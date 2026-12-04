// MinGW has no Windows Runtime Library. PPSSPP's D3D11 backend only needs ComPtr.
#pragma once

#include <cstddef>
#include <memory>
#include <type_traits>
#include <unknwn.h>

namespace Microsoft {
namespace WRL {

template <typename T>
class ComPtr {
public:
    ComPtr() noexcept : ptr_(nullptr) {}
    ComPtr(std::nullptr_t) noexcept : ptr_(nullptr) {}

    ComPtr(T* pointer) noexcept : ptr_(pointer)
    {
        if (ptr_)
            ptr_->AddRef();
    }

    ComPtr(const ComPtr& other) noexcept : ptr_(other.ptr_)
    {
        if (ptr_)
            ptr_->AddRef();
    }

    template <typename U, typename = std::enable_if_t<std::is_convertible_v<U*, T*> && !std::is_same_v<U, T>>>
    ComPtr(const ComPtr<U>& other) noexcept : ptr_(other.Get())
    {
        if (ptr_)
            ptr_->AddRef();
    }

    ComPtr(ComPtr&& other) noexcept : ptr_(other.ptr_)
    {
        other.ptr_ = nullptr;
    }

    ~ComPtr()
    {
        Reset();
    }

    ComPtr& operator=(std::nullptr_t) noexcept
    {
        Reset();
        return *this;
    }

    ComPtr& operator=(const ComPtr& other) noexcept
    {
        if (this != std::addressof(other))
            AttachAddRef(other.ptr_);
        return *this;
    }

    template <typename U, typename = std::enable_if_t<std::is_convertible_v<U*, T*> && !std::is_same_v<U, T>>>
    ComPtr& operator=(const ComPtr<U>& other) noexcept
    {
        AttachAddRef(other.Get());
        return *this;
    }

    ComPtr& operator=(ComPtr&& other) noexcept
    {
        if (this != std::addressof(other)) {
            Reset();
            ptr_ = other.ptr_;
            other.ptr_ = nullptr;
        }
        return *this;
    }

    ComPtr& operator=(T* pointer) noexcept
    {
        AttachAddRef(pointer);
        return *this;
    }

    T* operator->() const noexcept
    {
        return ptr_;
    }

    explicit operator bool() const noexcept
    {
        return ptr_ != nullptr;
    }

    bool operator!() const noexcept
    {
        return ptr_ == nullptr;
    }

    T* Get() const noexcept
    {
        return ptr_;
    }

    T** GetAddressOf() noexcept
    {
        return &ptr_;
    }

    T* const* GetAddressOf() const noexcept
    {
        return &ptr_;
    }

    T** ReleaseAndGetAddressOf() noexcept
    {
        Reset();
        return &ptr_;
    }

    // Out-parameter slot. Releases the current object so the caller can write a new pointer.
    T** operator&() noexcept
    {
        return ReleaseAndGetAddressOf();
    }

    unsigned long Reset() noexcept
    {
        T* released = ptr_;
        ptr_ = nullptr;
        return released ? released->Release() : 0;
    }

    void Attach(T* pointer) noexcept
    {
        if (ptr_)
            ptr_->Release();
        ptr_ = pointer;
    }

    T* Detach() noexcept
    {
        T* pointer = ptr_;
        ptr_ = nullptr;
        return pointer;
    }

    template <typename U>
    HRESULT As(ComPtr<U>* other) const noexcept
    {
        if (!other)
            return E_POINTER;
        return As(other->ReleaseAndGetAddressOf());
    }

    // &comPtr yields T** via operator&, which is how PPSSPP calls As.
    template <typename U>
    HRESULT As(U** other) const noexcept
    {
        if (!other)
            return E_POINTER;
        if (!ptr_) {
            *other = nullptr;
            return E_NOINTERFACE;
        }
        return ptr_->QueryInterface(__uuidof(U), reinterpret_cast<void**>(other));
    }

    bool operator==(const ComPtr& other) const noexcept
    {
        return ptr_ == other.ptr_;
    }

    bool operator!=(const ComPtr& other) const noexcept
    {
        return ptr_ != other.ptr_;
    }

    bool operator==(T* pointer) const noexcept
    {
        return ptr_ == pointer;
    }

    bool operator!=(T* pointer) const noexcept
    {
        return ptr_ != pointer;
    }

    bool operator==(std::nullptr_t) const noexcept
    {
        return ptr_ == nullptr;
    }

    bool operator!=(std::nullptr_t) const noexcept
    {
        return ptr_ != nullptr;
    }

    friend bool operator==(T* pointer, const ComPtr& self) noexcept
    {
        return self.ptr_ == pointer;
    }

    friend bool operator!=(T* pointer, const ComPtr& self) noexcept
    {
        return self.ptr_ != pointer;
    }

private:
    template <typename U>
    friend class ComPtr;

    void AttachAddRef(T* pointer) noexcept
    {
        if (pointer)
            pointer->AddRef();
        if (ptr_)
            ptr_->Release();
        ptr_ = pointer;
    }

    T* ptr_;
};

}  // namespace WRL
}  // namespace Microsoft
