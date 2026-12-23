#pragma once

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace progpu::native::text {

// The bytes of a font, compared by content.
class font_source_bytes final {
public:
    using value_type = std::byte;

    explicit font_source_bytes(std::span<const std::byte> bytes) noexcept : bytes_(bytes) {}

    const std::byte* data() const noexcept { return bytes_.data(); }
    std::size_t size() const noexcept { return bytes_.size(); }
    std::size_t capacity() const noexcept { return bytes_.size(); }
    bool empty() const noexcept { return bytes_.empty(); }
    auto begin() const noexcept { return bytes_.begin(); }
    auto end() const noexcept { return bytes_.end(); }
    const std::byte& operator[](std::size_t index) const noexcept { return bytes_[index]; }
    operator std::span<const std::byte>() const noexcept { return bytes_; }

    friend bool operator==(const font_source_bytes& left, std::span<const std::byte> right) noexcept {
        return std::equal(left.begin(), left.end(), right.begin(), right.end());
    }
    friend bool operator==(const font_source_bytes& left, const font_source_bytes& right) noexcept {
        return left == right.bytes_;
    }

private:
    std::span<const std::byte> bytes_;
};

// One original immutable memory-font owner, shared by native text contexts,
// selected hint configurations and snapshots. Collection index is source state,
// not a table offset or the context's fallback-palette index.
//
// The bytes are a copy, or belong to a caller that keeps them unchanged until
// the last snapshot of the font is gone and `release` has been called.
struct owned_font_source final {
    using release_callback = void (*)(void* owner);

private:
    const std::vector<std::byte> copy_{};
    void* owner_ = nullptr;
    release_callback release_ = nullptr;

public:
    const font_source_bytes bytes;
    const std::uint32_t face_index;

    owned_font_source(std::span<const std::byte> original, std::uint32_t index)
        : copy_(original.begin(), original.end()), bytes(copy_), face_index(index) {}

    struct borrow_tag final {};
    owned_font_source(borrow_tag, std::span<const std::byte> original, std::uint32_t index) noexcept
        : bytes(original), face_index(index) {}

    owned_font_source(const owned_font_source&) = delete;
    owned_font_source& operator=(const owned_font_source&) = delete;

    ~owned_font_source() {
        if (release_ != nullptr) release_(owner_);
    }

    // The last step of a successful import: before it, a failure leaves the
    // bytes with the caller.
    void adopt(void* owner, release_callback release) noexcept {
        owner_ = owner;
        release_ = release;
    }
};

} // namespace progpu::native::text
