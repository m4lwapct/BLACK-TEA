//! End-to-end typed SRV validation on the early pages of both heap types.
use super::{Shadow, heap_window_buffer};
use crate::hostmem::Pool;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_R32G32B32_FLOAT;
use windows::core::Interface;

#[test]
#[ignore = "Run alone on a D3D12 adapter"]
fn hardware_grid12() -> windows::core::Result<()> {
    const SIZE: u64 = 4 * 65536;
    const BASE: u64 = 0x10000000;
    let offsets = [
        736u64,
        3280,
        4208,
        6256,
        6848,
        9520,
        18944,
        20432,
        22960,
        23984,
        29072,
        35200,
        36800,
        41008,
        41056,
        43232,
        50608,
        54080,
        54320,
        56320,
        56656,
        63520,
        64064,
        73184,
        75104,
        76208,
        90320,
        97664,
        100928,
        101840,
        102608,
        104720,
        105440,
        108080,
        129632,
        0,
        4,
        8,
        65536,
        131072,
        SIZE - 12,
    ];
    // SAFETY: every live resource and descriptor remains held until both
    // command lists complete. Uploads and readbacks stay within SIZE.
    unsafe {
        if std::env::var_os("TEA_TEST_AGILITY").is_some() {
            let mut cfg: Option<ID3D12SDKConfiguration> = None;
            D3D12GetInterface(&CLSID_D3D12SDKConfiguration, &mut cfg)?;
            cfg.unwrap()
                .SetSDKVersion(620, windows::core::s!(".\\D3D12\\"))?;
        }
        let host = crate::host::host().expect("D3D12");
        let device = &host.device;
        let code = crate::host::compile(
            r#"
            Buffer<float3> src : register(t0);
            RWByteAddressBuffer dst : register(u0);
            cbuffer Params : register(b0) { uint index; };
            [RootSignature("DescriptorTable(SRV(t0)), UAV(u0), RootConstants(num32BitConstants=1,b0)")]
            [numthreads(1,1,1)]
            void main() { dst.Store3(index*12, asuint(src.Load(0))); }
        "#,
            windows::core::s!("main"),
            windows::core::s!("cs_5_1"),
        )?;
        let root: ID3D12RootSignature = device.CreateRootSignature(0, &code)?;
        let pso: ID3D12PipelineState =
            device.CreateComputePipelineState(&D3D12_COMPUTE_PIPELINE_STATE_DESC {
                pRootSignature: std::mem::transmute_copy(&root),
                CS: D3D12_SHADER_BYTECODE {
                    pShaderBytecode: code.as_ptr().cast(),
                    BytecodeLength: code.len(),
                },
                ..Default::default()
            })?;
        let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
        let queue: ID3D12CommandQueue = device.CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
            Type: kind,
            ..Default::default()
        })?;
        let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?;
        let (upload, ptr) = host.upload_buffer(Pool::Copies, SIZE).unwrap();
        for i in 0..SIZE as usize / 4 {
            ptr.cast::<f32>().add(i).write((i + 1) as f32);
        }
        let direct = crate::byteviews::supported(device);
        println!("native byte addressing: {direct}");
        if std::env::var_os("TEA_TEST_AGILITY").is_some() {
            assert!(direct);
        }
        for mode in 0..if direct { 3 } else { 2 } {
            let shadow = if mode == 0 {
                let (buffer, data, lines) = heap_window_buffer(BASE, SIZE).unwrap();
                std::ptr::copy_nonoverlapping(ptr, data, SIZE as usize);
                let gpu = buffer.GetGPUVirtualAddress();
                let mut s = Shadow::new(buffer, data, gpu, BASE, SIZE);
                s.lines = lines;
                s
            } else {
                let mut s = Shadow::fed_copy(BASE, SIZE).expect("fed copy");
                if mode == 2 {
                    let plain = host.uav_buffer(Pool::Copies, SIZE).unwrap();
                    let gpu = plain.GetGPUVirtualAddress();
                    s = Shadow::new(plain, std::ptr::null_mut(), gpu, BASE, SIZE);
                }
                s
            };
            let pool = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
            let views: ID3D12DescriptorHeap =
                device.CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                    Type: pool,
                    NumDescriptors: offsets.len() as u32,
                    Flags: D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                    ..Default::default()
                })?;
            let step = device.GetDescriptorHandleIncrementSize(pool) as usize;
            let mut accepted = Vec::new();
            for (i, &off) in offsets.iter().enumerate() {
                let at = D3D12_CPU_DESCRIPTOR_HANDLE {
                    ptr: views.GetCPUDescriptorHandleForHeapStart().ptr + i * step,
                };
                {
                    let first = u64::from(off >= 12 && i % 2 != 0);
                    let base = off - first * 12;
                    let desc = D3D12_SHADER_RESOURCE_VIEW_DESC {
                        Format: DXGI_FORMAT_R32G32B32_FLOAT,
                        ViewDimension: D3D12_SRV_DIMENSION_BUFFER,
                        Shader4ComponentMapping: D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
                        Anonymous: D3D12_SHADER_RESOURCE_VIEW_DESC_0 {
                            Buffer: D3D12_BUFFER_SRV {
                                FirstElement: first,
                                NumElements: 1,
                                ..Default::default()
                            },
                        },
                    };
                    crate::descriptor::host::buffer_srv_on(&shadow, BASE + base, 12, desc, at)
                        .expect("typed descriptor");
                }
                accepted.push((i, off));
            }
            println!(
                "mode {mode} descriptors {}/{}",
                accepted.len(),
                offsets.len()
            );
            if accepted.is_empty() {
                continue;
            }
            let alloc: ID3D12CommandAllocator = device.CreateCommandAllocator(kind)?;
            let list: ID3D12GraphicsCommandList =
                device.CreateCommandList(0, kind, &alloc, None)?;
            let dst = host.uav_buffer(Pool::Copies, 4096).unwrap();
            let read = host.read_back_buffer(Pool::Copies, 4096).unwrap();
            let sync = |n| -> windows::core::Result<()> {
                list.Close()?;
                queue.ExecuteCommandLists(&[Some(list.cast()?)]);
                queue.Signal(&fence, n)?;
                fence.SetEventOnCompletion(n, Default::default())?;
                assert_eq!(fence.GetCompletedValue(), n);
                Ok(())
            };
            if mode != 0 {
                list.CopyBufferRegion(&shadow.buffer, 0, &upload, 0, SIZE);
                sync(mode * 2 + 1)?;
                alloc.Reset()?;
                list.Reset(&alloc, None)?;
            }
            list.SetDescriptorHeaps(&[Some(views.clone())]);
            list.SetComputeRootSignature(&root);
            list.SetPipelineState(&pso);
            list.SetComputeRootUnorderedAccessView(1, dst.GetGPUVirtualAddress());
            for &(i, _) in &accepted {
                list.SetComputeRootDescriptorTable(
                    0,
                    D3D12_GPU_DESCRIPTOR_HANDLE {
                        ptr: views.GetGPUDescriptorHandleForHeapStart().ptr + (i * step) as u64,
                    },
                );
                list.SetComputeRoot32BitConstant(2, i as u32, 0);
                list.Dispatch(1, 1, 1);
            }
            list.ResourceBarrier(&[crate::host::transition(
                &dst,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATE_COPY_SOURCE,
            )]);
            list.CopyBufferRegion(&read, 0, &dst, 0, 4096);
            sync(mode * 2 + 2)?;
            let mut out = std::ptr::null_mut();
            read.Map(0, None, Some(&mut out))?;
            for &(i, off) in &accepted {
                for j in 0..3 {
                    let actual = out.cast::<f32>().add(i * 3 + j).read();
                    assert_eq!(
                        actual,
                        (off as usize / 4 + j + 1) as f32,
                        "mode {mode}, offset {off}, component {j}"
                    );
                }
            }
            read.Unmap(0, None);
            println!("mode {mode} exact RGB triplets {}", accepted.len());
        }
    }
    Ok(())
}
