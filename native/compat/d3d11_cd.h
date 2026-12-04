// MinGW's d3d11.h has most CD3D11_* helpers. These four are absent.
#pragma once

#include <cstring>
#include <d3d11.h>

struct CD3D11_RECT : D3D11_RECT
{
    CD3D11_RECT(LONG l, LONG t, LONG r, LONG b)
    {
        left = l;
        top = t;
        right = r;
        bottom = b;
    }
};

struct CD3D11_BOX : D3D11_BOX
{
    CD3D11_BOX(LONG l, LONG t, LONG f, LONG r, LONG b, LONG box_back)
    {
        left = static_cast<UINT>(l);
        top = static_cast<UINT>(t);
        front = static_cast<UINT>(f);
        right = static_cast<UINT>(r);
        bottom = static_cast<UINT>(b);
        back = static_cast<UINT>(box_back);
    }
};

struct CD3D11_VIEWPORT : D3D11_VIEWPORT
{
    CD3D11_VIEWPORT(FLOAT x, FLOAT y, FLOAT width, FLOAT height, FLOAT min_depth, FLOAT max_depth)
    {
        TopLeftX = x;
        TopLeftY = y;
        Width = width;
        Height = height;
        MinDepth = min_depth;
        MaxDepth = max_depth;
    }
};

struct CD3D11_UNORDERED_ACCESS_VIEW_DESC : D3D11_UNORDERED_ACCESS_VIEW_DESC
{
    CD3D11_UNORDERED_ACCESS_VIEW_DESC(ID3D11Resource*, D3D11_UAV_DIMENSION dimension,
                                      DXGI_FORMAT format, UINT mip_slice, UINT first_array_slice,
                                      UINT array_size)
    {
        std::memset(this, 0, sizeof(*this));
        Format = format;
        ViewDimension = dimension;
        if (dimension == D3D11_UAV_DIMENSION_TEXTURE2DARRAY)
        {
            Texture2DArray.MipSlice = mip_slice;
            Texture2DArray.FirstArraySlice = first_array_slice;
            Texture2DArray.ArraySize = array_size;
        }
    }
};

struct CD3D11_DEPTH_STENCIL_VIEW_DESC : D3D11_DEPTH_STENCIL_VIEW_DESC
{
    CD3D11_DEPTH_STENCIL_VIEW_DESC(D3D11_DSV_DIMENSION dimension, DXGI_FORMAT format, UINT mip_slice,
                                   UINT first_array_slice, UINT array_size, UINT flags)
    {
        std::memset(this, 0, sizeof(*this));
        Format = format;
        ViewDimension = dimension;
        Flags = flags;
        if (dimension == D3D11_DSV_DIMENSION_TEXTURE2DARRAY)
        {
            Texture2DArray.MipSlice = mip_slice;
            Texture2DArray.FirstArraySlice = first_array_slice;
            Texture2DArray.ArraySize = array_size;
        }
        else if (dimension == D3D11_DSV_DIMENSION_TEXTURE2DMSARRAY)
        {
            Texture2DMSArray.FirstArraySlice = first_array_slice;
            Texture2DMSArray.ArraySize = array_size;
        }
    }
};
