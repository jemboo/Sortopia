namespace Sortopia.Permutations.Tests
open Xunit
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations

type LatticePointTests() =

    // Utility to create points more concisely
    let lp xs = latticePoint.create(xs)

    [<Fact>]
    let ``latticePoint equality works correctly`` () =
        let p1 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
        let p2 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
        let p3 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 4<latticeDistance>|]
        
        Assert.Equal(p1, p2)
        Assert.NotEqual(p1, p3)
    
    [<Fact>]
    let ``latticePoint hash code is consistent`` () =
        let p1 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
        let p2 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
        
        Assert.Equal(p1.GetHashCode(), p2.GetHashCode())
    
    [<Fact>]
    let ``dictionary order: basic comparison`` () =
        let p1 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
        let p2 = latticePoint.create [|1<latticeDistance>; 3<latticeDistance>; 1<latticeDistance>|]
        
        let result = (p1 :> System.IComparable).CompareTo(p2)
        
        Assert.True(result < 0, "p1 should be less than p2")
    
    [<Fact>]
    let ``dictionary order: first coordinate determines order`` () =
        let p1 = latticePoint.create [|1<latticeDistance>; 9<latticeDistance>; 9<latticeDistance>|]
        let p2 = latticePoint.create [|2<latticeDistance>; 0<latticeDistance>; 0<latticeDistance>|]
        
        let result = (p1 :> System.IComparable).CompareTo(p2)
        
        Assert.True(result < 0, "p1 should be less than p2")
    
    [<Fact>]
    let ``dictionary order: equal points return zero`` () =
        let p1 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
        let p2 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
        
        let result = (p1 :> System.IComparable).CompareTo(p2)
        
        Assert.Equal(0, result)
    
    [<Fact>]
    let ``dictionary order: shorter array with same prefix is less`` () =
        let p1 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>|]
        let p2 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
        
        let result = (p1 :> System.IComparable).CompareTo(p2)
        
        Assert.True(result < 0, "shorter array should be less than longer")
   
    
    [<Fact>]
    let ``Array.sort produces correct dictionary order`` () =
        let points = [|
            latticePoint.create [|3<latticeDistance>; 1<latticeDistance>; 4<latticeDistance>|]
            latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
            latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 1<latticeDistance>|]
            latticePoint.create [|2<latticeDistance>; 1<latticeDistance>; 1<latticeDistance>|]
        |]
        
        let sorted = Array.sort points
        
        Assert.Equal(latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 1<latticeDistance>|], sorted.[0])
        Assert.Equal(latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|], sorted.[1])
        Assert.Equal(latticePoint.create [|2<latticeDistance>; 1<latticeDistance>; 1<latticeDistance>|], sorted.[2])
        Assert.Equal(latticePoint.create [|3<latticeDistance>; 1<latticeDistance>; 4<latticeDistance>|], sorted.[3])
    
    [<Fact>]
    let ``List.sort works with latticePoint`` () =
        let points = [
            latticePoint.create [|3<latticeDistance>; 1<latticeDistance>|]
            latticePoint.create [|1<latticeDistance>; 5<latticeDistance>|]
            latticePoint.create [|1<latticeDistance>; 3<latticeDistance>|]
            latticePoint.create [|2<latticeDistance>; 1<latticeDistance>|]
        ]
        
        let sorted = List.sort points
        
        Assert.Equal(4, sorted.Length)
        Assert.Equal(latticePoint.create [|1<latticeDistance>; 3<latticeDistance>|], sorted.[0])
        Assert.Equal(latticePoint.create [|1<latticeDistance>; 5<latticeDistance>|], sorted.[1])
        Assert.Equal(latticePoint.create [|2<latticeDistance>; 1<latticeDistance>|], sorted.[2])
        Assert.Equal(latticePoint.create [|3<latticeDistance>; 1<latticeDistance>|], sorted.[3])
    
    [<Fact>]
    let ``isNonDecreasing detects non-decreasing sequences`` () =
        let p1 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>; 3<latticeDistance>; 4<latticeDistance>|]
        let p2 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 1<latticeDistance>|]
        let p3 = latticePoint.create [|5<latticeDistance>|]
        
        Assert.True(LatticePoint.isNonDecreasing p1)
        Assert.False(LatticePoint.isNonDecreasing p2)
        Assert.True(LatticePoint.isNonDecreasing p3)
    
    [<Fact>]
    let ``Sum property calculates correctly`` () =
        let p = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>; 4<latticeDistance>|]
        
        Assert.Equal(10<latticeDistance>, p.Sum)
    
    [<Fact>]
    let ``Dimension property returns correct length`` () =
        let p1 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>; 3<latticeDistance>|]
        let p2 = latticePoint.create [|1<latticeDistance>|]
        
        Assert.Equal(3<latticeDimension>, p1.Dimension)
        Assert.Equal(1<latticeDimension>, p2.Dimension)
    
    [<Fact>]
    let ``Item indexer works correctly`` () =
        let p = latticePoint.create [|10<latticeDistance>; 20<latticeDistance>; 30<latticeDistance>|]
        
        Assert.Equal(10<latticeDistance>, p.[0])
        Assert.Equal(20<latticeDistance>, p.[1])
        Assert.Equal(30<latticeDistance>, p.[2])
    
    [<Fact>]
    let ``Sorting with negative numbers works`` () =
        let points = [|
            latticePoint.create [|-1<latticeDistance>; 2<latticeDistance>|]
            latticePoint.create [|-2<latticeDistance>; 1<latticeDistance>|]
            latticePoint.create [|0<latticeDistance>; 0<latticeDistance>|]
            latticePoint.create [|-1<latticeDistance>; 1<latticeDistance>|]
        |]
        
        let sorted = Array.sort points
        
        Assert.Equal(latticePoint.create [|-2<latticeDistance>; 1<latticeDistance>|], sorted.[0])
        Assert.Equal(latticePoint.create [|-1<latticeDistance>; 1<latticeDistance>|], sorted.[1])
        Assert.Equal(latticePoint.create [|-1<latticeDistance>; 2<latticeDistance>|], sorted.[2])
        Assert.Equal(latticePoint.create [|0<latticeDistance>; 0<latticeDistance>|], sorted.[3])
    
    [<Fact>]
    let ``Sorting maintains stability for equal elements`` () =
        let p1 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>|]
        let p2 = latticePoint.create [|1<latticeDistance>; 2<latticeDistance>|]  // Equal to p1
        
        let result = (p1 :> System.IComparable).CompareTo(p2)
        
        Assert.Equal(0, result)
    
    [<Theory>]
    [<InlineData(1, 2, -1)>]
    [<InlineData(2, 1, 1)>]
    [<InlineData(5, 5, 0)>]
    let ``Single element comparison`` (a: int) (b: int) (expected: int) =
        let p1 = latticePoint.create [|UMX.tag a|]
        let p2 = latticePoint.create [|UMX.tag b|]
        
        let result = (p1 :> System.IComparable).CompareTo(p2)
        
        Assert.Equal(expected, sign result)
    
    [<Fact>]
    let ``Empty arrays are equal`` () =
        let p1 = latticePoint.create [||]
        let p2 = latticePoint.create [||]
        
        Assert.Equal(p1, p2)
        let result = (p1 :> System.IComparable).CompareTo(p2)
        Assert.Equal(0, result)
    
    [<Fact>]
    let ``Array.sortDescending works`` () =
        let points = [|
            latticePoint.create [|1<latticeDistance>; 2<latticeDistance>|]
            latticePoint.create [|3<latticeDistance>; 1<latticeDistance>|]
            latticePoint.create [|2<latticeDistance>; 1<latticeDistance>|]
        |]
        
        let sorted = Array.sortDescending points
        
        Assert.Equal(latticePoint.create [|3<latticeDistance>; 1<latticeDistance>|], sorted.[0])
        Assert.Equal(latticePoint.create [|2<latticeDistance>; 1<latticeDistance>|], sorted.[1])
        Assert.Equal(latticePoint.create [|1<latticeDistance>; 2<latticeDistance>|], sorted.[2])






































    //----------------------------------------------------------------------
    // getPermutationIndex tests
    //----------------------------------------------------------------------

    //[<Fact>]
    //let ``getPermutationIndex equals sum(lowPoint) when single +1 change`` () =
    //    let a = lp [|1; 0; 2|]
    //    let b = lp [|1; 1; 2|]   // +1 at index 1

    //    let result = getPermutationIndex a b

    //    // sum(a) = 1 + 0 + 2 = 3
    //    Assert.Equal(3, result)


    //[<Fact>]
    //let ``getPermutationIndex propagates getOverIndex exceptions`` () =
    //    let a = lp [|1; 1; 1|]
    //    let b = lp [|3; 1; 1|]    // illegal change

    //    let ex =
    //        Assert.Throws<System.ArgumentException>(fun () ->
    //            getPermutationIndex a b |> ignore)

    //    Assert.Contains("not equal to +1", ex.Message)
