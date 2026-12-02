// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Threading.Tasks;

namespace JPSoftworks.TimersExtension.Services;

public interface IStorageService<T>
{
    IReadOnlyList<T> Load();

    Task Save(IReadOnlyList<T> items);
}